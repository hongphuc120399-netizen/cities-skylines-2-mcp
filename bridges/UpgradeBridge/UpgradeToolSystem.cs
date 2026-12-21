using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Game;
using Game.Buildings;
using Game.City;
using Game.Common;
using Game.Objects;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine.Scripting;

namespace UpgradeBridge
{
    public sealed partial class UpgradeDispatchSystem : GameSystemBase
    {
        private readonly ConcurrentQueue<PendingRequest> m_Queue = new ConcurrentQueue<PendingRequest>();
        private UpgradeToolSystem m_Tool;

        internal void Enqueue(PendingRequest req) => m_Queue.Enqueue(req);

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_Tool = World.GetOrCreateSystemManaged<UpgradeToolSystem>();
        }

        [Preserve]
        protected override void OnUpdate()
        {
            if (m_Tool == null || m_Tool.IsBusy) return;
            int guard = 0;
            while (guard++ < 8 && m_Queue.TryDequeue(out PendingRequest req))
            {
                if (m_Tool.ProcessRequest(req))
                    break;
            }
        }
    }

    public sealed partial class UpgradeToolSystem : ObjectToolBaseSystem
    {
        private enum Stage
        {
            Idle,
            CreateDefinitions,
            Apply,
            Finish,
        }

        private EntityQuery m_TempErrorQuery;
        private EntityQuery m_TempObjectQuery;
        private EntityQuery m_BuildingQuery;
        private CityConfigurationSystem m_CityConfig;

        private Stage m_Stage = Stage.Idle;
        private PendingRequest m_ActiveReq;
        private Entity m_OwnerEntity;
        private Entity m_UpgradePrefabEntity;
        private PrefabBase m_UpgradePrefab;
        private float3 m_TargetPos;
        private quaternion m_TargetRot;
        private bool m_IsInPlace;
        private bool m_DryRun;
        private Snap m_SnapFlags;
        private ToolBaseSystem m_PreviousTool;
        private bool m_Applied;
        private int m_BeforeInstalledCount;
        private float3 m_SnappedPos;
        private float m_SnappedYawDeg;

        public override string toolID => "UpgradeBridge.Tool";
        internal bool IsBusy => m_Stage != Stage.Idle;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_CityConfig = World.GetOrCreateSystemManaged<CityConfigurationSystem>();
            m_TempErrorQuery = EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<Game.Notifications.Icon>(),
                ComponentType.ReadOnly<Owner>(),
                ComponentType.ReadOnly<PrefabRef>());
            m_TempObjectQuery = EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<Temp>(),
                ComponentType.ReadOnly<Transform>(),
                ComponentType.ReadOnly<PrefabRef>());
            m_BuildingQuery = EntityManager.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Building>(),
                    ComponentType.ReadOnly<Transform>(),
                    ComponentType.ReadOnly<PrefabRef>(),
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Game.Buildings.ServiceUpgrade>(),
                },
            });
        }

        public override PrefabBase GetPrefab() => m_UpgradePrefab;
        public override bool TrySetPrefab(PrefabBase prefab) => false;

        [Preserve]
        protected override void OnStopRunning()
        {
            if (m_Stage != Stage.Idle && m_ToolSystem.activeTool != this)
            {
                FailActive(409, "another tool interrupted upgrade placement");
            }
            base.OnStopRunning();
        }

        [Preserve]
        protected override JobHandle OnUpdate(JobHandle inputDeps)
        {
            try
            {
                switch (m_Stage)
                {
                    case Stage.Idle:
                        applyMode = ApplyMode.None;
                        if (m_ToolSystem.activeTool == this)
                            m_ToolSystem.activeTool = m_DefaultToolSystem;
                        return inputDeps;

                    case Stage.CreateDefinitions:
                        applyMode = ApplyMode.Clear;
                        inputDeps = RunCreateDefinitions(inputDeps);
                        m_Stage = Stage.Apply;
                        break;

                    case Stage.Apply:
                        ReadSnappedTempTransform(out m_SnappedPos, out m_SnappedYawDeg);
                        bool allowed = GetAllowApply();
                        if (m_DryRun)
                        {
                            string errs = allowed ? "" : CollectErrors();
                            applyMode = ApplyMode.Clear;
                            string pname = m_UpgradePrefab != null ? m_UpgradePrefab.name : "";
                            string json = string.Format(
                                CultureInfo.InvariantCulture,
                                "{{\"dryRun\":true,\"valid\":{0},\"errors\":\"{1}\",\"owner\":\"{2}:{3}\",\"prefab\":\"{4}\",\"snappedPos\":{{\"x\":{5:F2},\"y\":{6:F2},\"z\":{7:F2}}},\"snappedRotDeg\":{8:F1}}}",
                                allowed ? "true" : "false", HttpResult.JsonEscape(errs),
                                m_OwnerEntity.Index, m_OwnerEntity.Version,
                                HttpResult.JsonEscape(pname),
                                m_SnappedPos.x, m_SnappedPos.y, m_SnappedPos.z, m_SnappedYawDeg);
                            CompleteActive(HttpResult.Ok(json));
                            Deactivate();
                            return inputDeps;
                        }
                        if (allowed)
                        {
                            applyMode = ApplyMode.Apply;
                            m_Applied = true;
                        }
                        else
                        {
                            string errs = CollectErrors();
                            applyMode = ApplyMode.Clear;
                            FailActive(409, $"upgrade blocked by game validation ({errs}); nothing was changed");
                            Deactivate();
                            return inputDeps;
                        }
                        m_Stage = Stage.Finish;
                        break;

                    case Stage.Finish:
                        applyMode = ApplyMode.None;
                        if (m_Applied)
                        {
                            int nowInstalled = 0;
                            string lastUpgradeEnt = "";
                            if (EntityManager.Exists(m_OwnerEntity) && EntityManager.HasBuffer<InstalledUpgrade>(m_OwnerEntity))
                            {
                                DynamicBuffer<InstalledUpgrade> buf = EntityManager.GetBuffer<InstalledUpgrade>(m_OwnerEntity);
                                nowInstalled = buf.Length;
                                if (buf.Length > 0)
                                {
                                    Entity last = buf[buf.Length - 1].m_Upgrade;
                                    lastUpgradeEnt = $"{last.Index}:{last.Version}";
                                }
                            }
                            string pname = m_UpgradePrefab != null ? m_UpgradePrefab.name : "";
                            string json = string.Format(
                                CultureInfo.InvariantCulture,
                                "{{\"applied\":true,\"owner\":\"{0}:{1}\",\"prefab\":\"{2}\",\"upgradeEntity\":\"{3}\",\"installedBefore\":{4},\"installedAfter\":{5},\"x\":{6:F2},\"y\":{7:F2},\"z\":{8:F2},\"rotDeg\":{9:F1}}}",
                                m_OwnerEntity.Index, m_OwnerEntity.Version,
                                HttpResult.JsonEscape(pname), lastUpgradeEnt,
                                m_BeforeInstalledCount, nowInstalled,
                                m_SnappedPos.x, m_SnappedPos.y, m_SnappedPos.z, m_SnappedYawDeg);
                            CompleteActive(HttpResult.Ok(json));
                        }
                        Deactivate();
                        break;
                }
            }
            catch (Exception ex)
            {
                Mod.Log?.Warn($"UpgradeToolSystem error in {m_Stage}: {ex}");
                FailActive(500, $"{ex.GetType().Name}: {ex.Message}");
                applyMode = ApplyMode.Clear;
                Deactivate();
            }
            return inputDeps;
        }

        internal bool ProcessRequest(PendingRequest req)
        {
            switch (req.Path)
            {
                case "/upgrades":
                    req.Tcs.TrySetResult(HandleListUpgrades(req));
                    return false;
                case "/buildings/upgradeable":
                    req.Tcs.TrySetResult(HandleUpgradeableBuildings(req));
                    return false;
                case "/upgrade/place":
                    if (req.Method != "POST") { req.Tcs.TrySetResult(HttpResult.Err(405, "use POST")); return false; }
                    return HandleQueueUpgrade(req);
                default:
                    req.Tcs.TrySetResult(HttpResult.Err(404, "endpoints: /ping /upgrades?index=X&version=V /buildings/upgradeable?x=..&z=..&radius=.. POST /upgrade/place?owner=X:V&prefab=NAME[&x=..&z=..&rotation=..&snap=auto|owner|road|none&dryRun=true]"));
                    return false;
            }
        }

        private static float QuatToYawDeg(quaternion q)
        {
            float3 fwd = math.mul(q, new float3(0f, 0f, 1f));
            float deg = math.degrees(math.atan2(fwd.x, fwd.z));
            if (deg < 0f) deg += 360f;
            return deg;
        }

        private void ReadSnappedTempTransform(out float3 pos, out float yawDeg)
        {
            pos = m_TargetPos;
            yawDeg = QuatToYawDeg(m_TargetRot);
            using (NativeArray<Entity> temps = m_TempObjectQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity t in temps)
                {
                    Entity pf = EntityManager.GetComponentData<PrefabRef>(t).m_Prefab;
                    if (pf == m_UpgradePrefabEntity)
                    {
                        Transform tr = EntityManager.GetComponentData<Transform>(t);
                        pos = tr.m_Position;
                        yawDeg = QuatToYawDeg(tr.m_Rotation);
                        return;
                    }
                }
            }
        }

        private HttpResult HandleUpgradeableBuildings(PendingRequest req)
        {
            float cx = 0f, cz = 0f;
            bool hasFilter = TryGetFloat(req.Query, "x", out cx) && TryGetFloat(req.Query, "z", out cz);
            float rad = TryGetFloat(req.Query, "radius", out float r) ? math.clamp(r, 10f, 15000f) : 15000f;

            var sb = new StringBuilder();
            sb.Append("{\"buildings\":[");
            bool first = true;
            using (NativeArray<Entity> bldgs = m_BuildingQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity b in bldgs)
                {
                    Entity pf = EntityManager.GetComponentData<PrefabRef>(b).m_Prefab;
                    if (!EntityManager.HasBuffer<BuildingUpgradeElement>(pf)) continue;
                    DynamicBuffer<BuildingUpgradeElement> elems = EntityManager.GetBuffer<BuildingUpgradeElement>(pf);
                    if (elems.Length == 0) continue;

                    Transform tr = EntityManager.GetComponentData<Transform>(b);
                    if (hasFilter && math.distance(tr.m_Position.xz, new float2(cx, cz)) > rad) continue;

                    PrefabBase pb = m_PrefabSystem.GetPrefab<PrefabBase>(pf);
                    int instCnt = EntityManager.HasBuffer<InstalledUpgrade>(b) ? EntityManager.GetBuffer<InstalledUpgrade>(b).Length : 0;
                    int lw = 0, ld = 0;
                    if (EntityManager.HasComponent<BuildingData>(pf))
                    {
                        int2 ls = EntityManager.GetComponentData<BuildingData>(pf).m_LotSize;
                        lw = ls.x * 8; ld = ls.y * 8;
                    }
                    if (!first) sb.Append(',');
                    first = false;
                    sb.AppendFormat(CultureInfo.InvariantCulture,
                        "{{\"entity\":\"{0}:{1}\",\"prefab\":\"{2}\",\"x\":{3:F1},\"z\":{4:F1},\"facingDeg\":{5:F1},\"lotW\":{6},\"lotD\":{7},\"upgradeTypes\":{8},\"installed\":{9}}}",
                        b.Index, b.Version, HttpResult.JsonEscape(pb != null ? pb.name : ""),
                        tr.m_Position.x, tr.m_Position.z, QuatToYawDeg(tr.m_Rotation),
                        lw, ld, elems.Length, instCnt);
                }
            }
            sb.Append("]}");
            return HttpResult.Ok(sb.ToString());
        }

        private bool TryParseOwner(Dictionary<string, string> q, out Entity owner, out HttpResult err)
        {
            owner = Entity.Null;
            err = null;
            int idx = 0, ver = 0;
            if (q.TryGetValue("owner", out string ow) && !string.IsNullOrEmpty(ow))
            {
                string[] parts = ow.Split(':');
                if (parts.Length != 2 || !int.TryParse(parts[0], out idx) || !int.TryParse(parts[1], out ver))
                {
                    err = HttpResult.Err(400, "invalid owner format; use owner=index:version");
                    return false;
                }
            }
            else if (q.TryGetValue("index", out string sIdx) && q.TryGetValue("version", out string sVer) &&
                     int.TryParse(sIdx, out idx) && int.TryParse(sVer, out ver))
            {
            }
            else
            {
                err = HttpResult.Err(400, "provide owner=index:version (or index=&version=)");
                return false;
            }

            owner = new Entity { Index = idx, Version = ver };
            if (!EntityManager.Exists(owner) || !EntityManager.HasComponent<PrefabRef>(owner))
            {
                err = HttpResult.Err(404, $"owner building {idx}:{ver} does not exist");
                return false;
            }
            return true;
        }

        private HttpResult HandleListUpgrades(PendingRequest req)
        {
            if (!TryParseOwner(req.Query, out Entity owner, out HttpResult err)) return err;
            Entity ownerPrefabEnt = EntityManager.GetComponentData<PrefabRef>(owner).m_Prefab;
            PrefabBase ownerPb = m_PrefabSystem.GetPrefab<PrefabBase>(ownerPrefabEnt);
            Transform tr = EntityManager.HasComponent<Transform>(owner) ? EntityManager.GetComponentData<Transform>(owner) : default;
            int ownerW = 0, ownerD = 0;
            if (EntityManager.HasComponent<BuildingData>(ownerPrefabEnt))
            {
                int2 ls = EntityManager.GetComponentData<BuildingData>(ownerPrefabEnt).m_LotSize;
                ownerW = ls.x * 8; ownerD = ls.y * 8;
            }

            var installedCounts = new Dictionary<Entity, int>();
            var installedList = new List<string>();
            if (EntityManager.HasBuffer<InstalledUpgrade>(owner))
            {
                DynamicBuffer<InstalledUpgrade> buf = EntityManager.GetBuffer<InstalledUpgrade>(owner);
                for (int i = 0; i < buf.Length; i++)
                {
                    Entity u = buf[i].m_Upgrade;
                    if (EntityManager.Exists(u) && EntityManager.HasComponent<PrefabRef>(u))
                    {
                        Entity up = EntityManager.GetComponentData<PrefabRef>(u).m_Prefab;
                        installedCounts[up] = installedCounts.TryGetValue(up, out int c) ? c + 1 : 1;
                        PrefabBase upb = m_PrefabSystem.GetPrefab<PrefabBase>(up);
                        Transform utr = EntityManager.HasComponent<Transform>(u) ? EntityManager.GetComponentData<Transform>(u) : default;
                        installedList.Add(string.Format(CultureInfo.InvariantCulture,
                            "{{\"entity\":\"{0}:{1}\",\"prefab\":\"{2}\",\"x\":{3:F1},\"z\":{4:F1}}}",
                            u.Index, u.Version, HttpResult.JsonEscape(upb != null ? upb.name : "?"),
                            utr.m_Position.x, utr.m_Position.z));
                    }
                }
            }

            var sb = new StringBuilder();
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "{{\"owner\":\"{0}:{1}\",\"prefab\":\"{2}\",\"pos\":{{\"x\":{3:F2},\"y\":{4:F2},\"z\":{5:F2}}},\"facingDeg\":{6:F1},\"ownerLotW\":{7},\"ownerLotD\":{8},\"installed\":[{9}],\"available\":[",
                owner.Index, owner.Version, HttpResult.JsonEscape(ownerPb != null ? ownerPb.name : ""),
                tr.m_Position.x, tr.m_Position.y, tr.m_Position.z,
                QuatToYawDeg(tr.m_Rotation), ownerW, ownerD,
                string.Join(",", installedList));

            bool first = true;
            if (EntityManager.HasBuffer<BuildingUpgradeElement>(ownerPrefabEnt))
            {
                DynamicBuffer<BuildingUpgradeElement> elems = EntityManager.GetBuffer<BuildingUpgradeElement>(ownerPrefabEnt);
                for (int i = 0; i < elems.Length; i++)
                {
                    Entity uPref = elems[i].m_Upgrade;
                    PrefabBase upb = m_PrefabSystem.GetPrefab<PrefabBase>(uPref);
                    if (upb == null) continue;
                    bool hasBldg = EntityManager.HasComponent<BuildingData>(uPref);
                    bool hasExt = EntityManager.HasComponent<BuildingExtensionData>(uPref);
                    bool hasSvc = EntityManager.HasComponent<ServiceUpgradeData>(uPref);
                    bool hasPod = EntityManager.HasComponent<PlaceableObjectData>(uPref);
                    string kind = hasBldg ? "subbuilding" : (hasExt ? "fixed_extension" : "inplace_upgrade");
                    int lotW = 0, lotD = 0;
                    float3 extOff = float3.zero;
                    if (hasBldg)
                    {
                        int2 ls = EntityManager.GetComponentData<BuildingData>(uPref).m_LotSize;
                        lotW = ls.x * 8; lotD = ls.y * 8;
                    }
                    else if (hasExt)
                    {
                        BuildingExtensionData bed = EntityManager.GetComponentData<BuildingExtensionData>(uPref);
                        lotW = bed.m_LotSize.x * 8; lotD = bed.m_LotSize.y * 8;
                        extOff = bed.m_Position;
                    }
                    ServiceUpgradeData sud = hasSvc ? EntityManager.GetComponentData<ServiceUpgradeData>(uPref) : default;
                    string pFlags = hasPod ? EntityManager.GetComponentData<PlaceableObjectData>(uPref).m_Flags.ToString() : "None";
                    int inst = installedCounts.TryGetValue(uPref, out int ic) ? ic : 0;

                    if (!first) sb.Append(',');
                    first = false;
                    sb.AppendFormat(CultureInfo.InvariantCulture,
                        "{{\"name\":\"{0}\",\"kind\":\"{1}\",\"lotW\":{2},\"lotD\":{3},\"forbidMultiple\":{4},\"maxDist\":{5:F1},\"maxOffset\":{6},\"placementFlags\":\"{7}\",\"cost\":{8},\"installed\":{9},\"localOffset\":[{10:F1},{11:F1},{12:F1}]}}",
                        HttpResult.JsonEscape(upb.name), kind, lotW, lotD,
                        sud.m_ForbidMultiple ? "true" : "false", sud.m_MaxPlacementDistance, sud.m_MaxPlacementOffset,
                        HttpResult.JsonEscape(pFlags), sud.m_UpgradeCost, inst,
                        extOff.x, extOff.y, extOff.z);
                }
            }
            sb.Append("]}");
            return HttpResult.Ok(sb.ToString());
        }

        private bool HandleQueueUpgrade(PendingRequest req)
        {
            if (!TryParseOwner(req.Query, out Entity owner, out HttpResult err))
            {
                req.Tcs.TrySetResult(err);
                return false;
            }
            if (!req.Query.TryGetValue("prefab", out string prefabName) || string.IsNullOrEmpty(prefabName))
            {
                req.Tcs.TrySetResult(HttpResult.Err(400, "provide ?prefab=<upgrade name from /upgrades>"));
                return false;
            }

            Entity ownerPrefabEnt = EntityManager.GetComponentData<PrefabRef>(owner).m_Prefab;
            Entity foundPref = Entity.Null;
            PrefabBase foundPb = null;

            if (EntityManager.HasBuffer<BuildingUpgradeElement>(ownerPrefabEnt))
            {
                DynamicBuffer<BuildingUpgradeElement> elems = EntityManager.GetBuffer<BuildingUpgradeElement>(ownerPrefabEnt);
                for (int i = 0; i < elems.Length; i++)
                {
                    Entity uPref = elems[i].m_Upgrade;
                    PrefabBase upb = m_PrefabSystem.GetPrefab<PrefabBase>(uPref);
                    if (upb != null && string.Equals(upb.name, prefabName, StringComparison.OrdinalIgnoreCase))
                    {
                        foundPref = uPref; foundPb = upb; break;
                    }
                }
            }
            if (foundPref == Entity.Null)
            {
                req.Tcs.TrySetResult(HttpResult.Err(404, $"upgrade '{prefabName}' is not a valid upgrade for owner {owner.Index}:{owner.Version} (see GET /upgrades?index={owner.Index}&version={owner.Version})"));
                return false;
            }

            Transform ownerTr = EntityManager.GetComponentData<Transform>(owner);
            bool hasBldg = EntityManager.HasComponent<BuildingData>(foundPref);
            bool hasExt = EntityManager.HasComponent<BuildingExtensionData>(foundPref);
            bool dryRun = req.Query.TryGetValue("dryRun", out string drStr) && string.Equals(drStr, "true", StringComparison.OrdinalIgnoreCase);

            float3 pos;
            quaternion rot;
            bool isInPlace = false;
            Snap snap = Snap.OwnerSide | Snap.NetSide | Snap.ExistingGeometry | Snap.LotGrid;

            if (!hasBldg)
            {
                isInPlace = true;
                rot = ownerTr.m_Rotation;
                if (hasExt)
                {
                    BuildingExtensionData bed = EntityManager.GetComponentData<BuildingExtensionData>(foundPref);
                    pos = ObjectUtils.LocalToWorld(ownerTr, bed.m_Position);
                }
                else
                {
                    pos = ownerTr.m_Position;
                }
                snap = Snap.None;
            }
            else
            {
                if (!TryGetFloat(req.Query, "x", out float px) || !TryGetFloat(req.Query, "z", out float pz))
                {
                    req.Tcs.TrySetResult(HttpResult.Err(400, $"subbuilding extension '{foundPb.name}' requires x and z coordinates"));
                    return false;
                }
                float py = ownerTr.m_Position.y;
                try
                {
                    TerrainHeightData thd = m_TerrainSystem.GetHeightData();
                    py = TerrainUtils.SampleHeight(ref thd, new float3(px, 0f, pz));
                }
                catch { }
                pos = new float3(px, py, pz);
                if (TryGetFloat(req.Query, "rotation", out float deg))
                    rot = quaternion.RotateY(math.radians(deg));
                else
                    rot = ownerTr.m_Rotation;

                if (req.Query.TryGetValue("snap", out string sMode))
                {
                    if (string.Equals(sMode, "none", StringComparison.OrdinalIgnoreCase))
                        snap = Snap.None;
                    else if (string.Equals(sMode, "road", StringComparison.OrdinalIgnoreCase))
                        snap = Snap.NetSide | Snap.ExistingGeometry | Snap.LotGrid;
                    else if (string.Equals(sMode, "owner", StringComparison.OrdinalIgnoreCase))
                        snap = Snap.OwnerSide | Snap.ExistingGeometry | Snap.LotGrid;
                }
            }

            m_BeforeInstalledCount = EntityManager.HasBuffer<InstalledUpgrade>(owner)
                ? EntityManager.GetBuffer<InstalledUpgrade>(owner).Length : 0;
            m_OwnerEntity = owner;
            m_UpgradePrefabEntity = foundPref;
            m_UpgradePrefab = foundPb;
            m_TargetPos = pos;
            m_TargetRot = rot;
            m_IsInPlace = isInPlace;
            m_DryRun = dryRun;
            m_SnapFlags = snap;
            m_ActiveReq = req;
            m_Applied = false;
            m_Stage = Stage.CreateDefinitions;
            m_PreviousTool = m_ToolSystem.activeTool;
            m_ToolSystem.activeTool = this;
            return true;
        }

        private JobHandle RunCreateDefinitions(JobHandle inputDeps)
        {
            var cps = new NativeList<ControlPoint>(1, Allocator.TempJob);
            cps.Add(new ControlPoint
            {
                m_Position = m_TargetPos,
                m_HitPosition = m_TargetPos,
                m_Rotation = m_TargetRot,
                m_OriginalEntity = m_IsInPlace ? m_OwnerEntity : Entity.Null,
                m_SnapPriority = new float2(100f, 100f),
            });
            var att = new NativeReference<AttachmentData>(Allocator.TempJob);
            Entity theme = m_CityConfig != null ? m_CityConfig.defaultTheme : Entity.Null;
            bool lht = m_CityConfig != null && m_CityConfig.leftHandTraffic;

            inputDeps = base.CreateDefinitions(
                m_UpgradePrefabEntity,
                Entity.Null,
                Entity.Null,
                m_OwnerEntity,
                Entity.Null,
                Entity.Null,
                theme,
                cps,
                att,
                false,
                lht,
                false,
                false,
                0f, 0f, 0f, 0f, 0f,
                RandomSeed.Next(),
                m_SnapFlags,
                Game.Tools.AgeMask.Sapling,
                false,
                0f,
                false,
                default,
                inputDeps);

            cps.Dispose(inputDeps);
            att.Dispose(inputDeps);
            return inputDeps;
        }

        private string CollectErrors()
        {
            var set = new HashSet<string>();
            using (NativeArray<Entity> icons = m_TempErrorQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in icons)
                {
                    Entity ow = EntityManager.GetComponentData<Owner>(e).m_Owner;
                    if (!EntityManager.Exists(ow) || !EntityManager.HasComponent<Temp>(ow)) continue;
                    Entity pr = EntityManager.GetComponentData<PrefabRef>(e).m_Prefab;
                    PrefabBase pb = m_PrefabSystem.GetPrefab<PrefabBase>(pr);
                    if (pb != null) set.Add(pb.name);
                }
            }
            return set.Count > 0 ? string.Join(", ", set) : "unknown validation error";
        }

        private void CompleteActive(HttpResult res)
        {
            m_ActiveReq?.Tcs.TrySetResult(res);
            m_ActiveReq = null;
        }

        private void FailActive(int status, string msg) => CompleteActive(HttpResult.Err(status, msg));

        private void Deactivate()
        {
            m_Stage = Stage.Idle;
            m_Applied = false;
            m_DryRun = false;
            m_OwnerEntity = Entity.Null;
            m_UpgradePrefabEntity = Entity.Null;
            m_UpgradePrefab = null;
            if (m_ToolSystem.activeTool == this)
                m_ToolSystem.activeTool = m_PreviousTool != null && m_PreviousTool != this ? m_PreviousTool : m_DefaultToolSystem;
            m_PreviousTool = null;
        }

        private static bool TryGetFloat(Dictionary<string, string> q, string key, out float val)
        {
            val = 0f;
            return q.TryGetValue(key, out string s) && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out val);
        }
    }
}
