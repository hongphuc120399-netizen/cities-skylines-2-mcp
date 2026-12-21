using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Game;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine.Scripting;

namespace RoundaboutBridge
{
    /// <summary>Runs every MainLoop frame (even when paused) to drain HTTP requests safely on the main thread.</summary>
    public sealed partial class RoundaboutDispatchSystem : GameSystemBase
    {
        private readonly ConcurrentQueue<PendingRequest> m_Queue = new ConcurrentQueue<PendingRequest>();
        private RoundaboutToolSystem m_Tool;

        internal void Enqueue(PendingRequest req) => m_Queue.Enqueue(req);

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_Tool = World.GetOrCreateSystemManaged<RoundaboutToolSystem>();
        }

        [Preserve]
        protected override void OnUpdate()
        {
            if (m_Tool == null || m_Tool.IsBusy) return;
            int guard = 0;
            while (guard++ < 8 && m_Queue.TryDequeue(out PendingRequest req))
            {
                if (m_Tool.ProcessRequest(req))
                    break; // Tool frame started; wait for it to finish before dequeuing next.
            }
        }
    }

    public sealed partial class RoundaboutToolSystem : ObjectToolBaseSystem
    {
        private enum Stage
        {
            Idle,
            CreateDefinitions,
            Apply,
            Finish,
        }

        private EntityQuery m_RoundaboutPrefabQuery;
        private EntityQuery m_NodeQuery;
        private EntityQuery m_TempErrorQuery;
        private CityConfigurationSystem m_CityConfig;

        private Stage m_Stage = Stage.Idle;
        private PendingRequest m_ActiveReq;
        private Entity m_TargetNode;
        private Entity m_TargetOriginalObject;
        private Entity m_PendingPrefabEntity;
        private PrefabBase m_PendingPrefab;
        private ToolBaseSystem m_PreviousTool;
        private bool m_Applied;
        private string m_ConnectedSummary;

        public override string toolID => "RoundaboutBridge.Tool";
        internal bool IsBusy => m_Stage != Stage.Idle;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_CityConfig = World.GetOrCreateSystemManaged<CityConfigurationSystem>();
            m_RoundaboutPrefabQuery = EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<PrefabData>(),
                ComponentType.ReadOnly<NetObjectData>(),
                ComponentType.ReadOnly<ObjectGeometryData>());
            m_NodeQuery = EntityManager.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Node>(),
                    ComponentType.ReadOnly<ConnectedEdge>(),
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Deleted>(),
                },
            });
            m_TempErrorQuery = EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<Game.Notifications.Icon>(),
                ComponentType.ReadOnly<Owner>(),
                ComponentType.ReadOnly<PrefabRef>());
        }

        public override PrefabBase GetPrefab() => m_PendingPrefab;

        public override bool TrySetPrefab(PrefabBase prefab) => false;

        [Preserve]
        protected override void OnStopRunning()
        {
            if (m_Stage != Stage.Idle && m_ToolSystem.activeTool != this)
            {
                FailActive(409, "another tool interrupted roundabout placement");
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
                        if (GetAllowApply())
                        {
                            applyMode = ApplyMode.Apply;
                            m_Applied = true;
                        }
                        else
                        {
                            string errs = CollectErrors();
                            applyMode = ApplyMode.Clear;
                            FailActive(409, $"roundabout blocked by game validation ({errs}); nothing was changed");
                            Deactivate();
                            return inputDeps;
                        }
                        m_Stage = Stage.Finish;
                        break;

                    case Stage.Finish:
                        applyMode = ApplyMode.None;
                        if (m_Applied)
                        {
                            bool hasRb = EntityManager.Exists(m_TargetNode) && EntityManager.HasComponent<Game.Net.Roundabout>(m_TargetNode);
                            float rad = hasRb ? EntityManager.GetComponentData<Game.Net.Roundabout>(m_TargetNode).m_Radius : 0f;
                            string pname = m_PendingPrefab != null ? m_PendingPrefab.name : "";
                            string json = string.Format(
                                CultureInfo.InvariantCulture,
                                "{{\"applied\":true,\"node\":\"{0}:{1}\",\"prefab\":\"{2}\",\"hasRoundabout\":{3},\"radius\":{4:F2},\"connectedRoads\":{5}}}",
                                m_TargetNode.Index, m_TargetNode.Version, HttpResult.JsonEscape(pname),
                                hasRb ? "true" : "false", rad, m_ConnectedSummary ?? "[]");
                            CompleteActive(HttpResult.Ok(json));
                        }
                        Deactivate();
                        break;
                }
            }
            catch (Exception ex)
            {
                Mod.Log?.Warn($"RoundaboutToolSystem error in {m_Stage}: {ex}");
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
                case "/prefabs":
                    req.Tcs.TrySetResult(HandlePrefabs());
                    return false;
                case "/junctions":
                    req.Tcs.TrySetResult(HandleJunctions(req));
                    return false;
                case "/roundabout/remove":
                    if (req.Method != "POST") { req.Tcs.TrySetResult(HttpResult.Err(405, "use POST")); return false; }
                    req.Tcs.TrySetResult(HandleRemove(req));
                    return false;
                case "/roundabout":
                    if (req.Method != "POST") { req.Tcs.TrySetResult(HttpResult.Err(405, "use POST")); return false; }
                    return HandleQueuePlace(req);
                default:
                    req.Tcs.TrySetResult(HttpResult.Err(404, "endpoints: /ping /prefabs /junctions /roundabout /roundabout/remove"));
                    return false;
            }
        }

        private HttpResult HandlePrefabs()
        {
            var sb = new StringBuilder();
            sb.Append("{\"prefabs\":[");
            bool first = true;
            using (NativeArray<Entity> entities = m_RoundaboutPrefabQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    NetObjectData nod = EntityManager.GetComponentData<NetObjectData>(e);
                    if ((nod.m_Categories & NetObjectCategories.Roundabout) == 0)
                        continue;
                    PrefabBase pb = m_PrefabSystem.GetPrefab<PrefabBase>(e);
                    if (pb == null) continue;
                    ObjectGeometryData og = EntityManager.GetComponentData<ObjectGeometryData>(e);
                    if (!first) sb.Append(',');
                    first = false;
                    sb.AppendFormat(
                        CultureInfo.InvariantCulture,
                        "{{\"name\":\"{0}\",\"entity\":\"{1}:{2}\",\"sizeX\":{3:F2},\"sizeZ\":{4:F2},\"radius\":{5:F2}}}",
                        HttpResult.JsonEscape(pb.name), e.Index, e.Version, og.m_Size.x, og.m_Size.z,
                        math.max(og.m_Size.x, og.m_Size.z) * 0.5f);
                }
            }
            sb.Append("]}");
            return HttpResult.Ok(sb.ToString());
        }

        private HttpResult HandleJunctions(PendingRequest req)
        {
            float cx = GetFloat(req.Query, "x", 0f);
            float cz = GetFloat(req.Query, "z", 0f);
            float rad = math.clamp(GetFloat(req.Query, "radius", 120f), 5f, 2000f);

            var sb = new StringBuilder();
            sb.Append("{\"junctions\":[");
            bool first = true;
            using (NativeArray<Entity> nodes = m_NodeQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity n in nodes)
                {
                    float3 p = EntityManager.GetComponentData<Node>(n).m_Position;
                    if (math.distance(p.xz, new float2(cx, cz)) > rad) continue;
                    DynamicBuffer<ConnectedEdge> ces = EntityManager.GetBuffer<ConnectedEdge>(n);
                    if (ces.Length < 3) continue;

                    CheckNodeRoads(n, out bool exceedsSafeWidth, out string blockReason, out float maxW, out int roadEdges, out string roadsJson);
                    if (roadEdges < 3) continue;

                    bool hasRb = EntityManager.HasComponent<Game.Net.Roundabout>(n);
                    float rbRad = hasRb ? EntityManager.GetComponentData<Game.Net.Roundabout>(n).m_Radius : 0f;
                    if (!first) sb.Append(',');
                    first = false;
                    sb.AppendFormat(
                        CultureInfo.InvariantCulture,
                        "{{\"index\":{0},\"version\":{1},\"x\":{2:F2},\"y\":{3:F2},\"z\":{4:F2},\"roadEdges\":{5},\"maxRoadWidth\":{6:F1},\"exceedsSafeWidth\":{7},\"hasRoundabout\":{8},\"roundaboutRadius\":{9:F2},\"roads\":{10}}}",
                        n.Index, n.Version, p.x, p.y, p.z, roadEdges, maxW,
                        exceedsSafeWidth ? "true" : "false", hasRb ? "true" : "false", rbRad, roadsJson);
                }
            }
            sb.Append("]}");
            return HttpResult.Ok(sb.ToString());
        }

        private HttpResult HandleRemove(PendingRequest req)
        {
            if (!TryGetNode(req.Query, out Entity node, out HttpResult err)) return err;
            Entity existing = FindAttachedRoundabout(node);
            if (existing == Entity.Null)
                return HttpResult.Ok("{\"removed\":false,\"note\":\"no roundabout object attached to node\"}");
            EntityManager.AddComponent<Deleted>(existing);
            EntityManager.AddComponent<Updated>(node);
            if (EntityManager.HasBuffer<ConnectedEdge>(node))
            {
                DynamicBuffer<ConnectedEdge> ces = EntityManager.GetBuffer<ConnectedEdge>(node);
                for (int i = 0; i < ces.Length; i++)
                {
                    if (EntityManager.Exists(ces[i].m_Edge))
                        EntityManager.AddComponent<Updated>(ces[i].m_Edge);
                }
            }
            return HttpResult.Ok($"{{\"removed\":true,\"entity\":\"{existing.Index}:{existing.Version}\"}}");
        }

        private bool HandleQueuePlace(PendingRequest req)
        {
            if (!TryGetNode(req.Query, out Entity node, out HttpResult err))
            {
                req.Tcs.TrySetResult(err);
                return false;
            }
            if (!req.Query.TryGetValue("prefab", out string prefabName) || string.IsNullOrEmpty(prefabName))
            {
                req.Tcs.TrySetResult(HttpResult.Err(400, "provide ?prefab=<name from /prefabs>"));
                return false;
            }
            if (!TryFindRoundaboutPrefab(prefabName, out Entity prefabEntity, out PrefabBase prefab))
            {
                req.Tcs.TrySetResult(HttpResult.Err(404, $"unknown roundabout prefab '{prefabName}' (see GET /prefabs)"));
                return false;
            }

            // Guard against geometry distortion on ultra-wide arterials (>44m) unless force=true is passed.
            CheckNodeRoads(node, out bool exceedsSafeWidth, out string blockReason, out float maxW, out int roadEdges, out string roadsJson);
            if (roadEdges < 3)
            {
                req.Tcs.TrySetResult(HttpResult.Err(400, $"node {node.Index}:{node.Version} only has {roadEdges} road edges (need >= 3)"));
                return false;
            }
            bool force = req.Query.TryGetValue("force", out string forceStr)
                && string.Equals(forceStr, "true", StringComparison.OrdinalIgnoreCase);
            if (exceedsSafeWidth && !force)
            {
                req.Tcs.TrySetResult(HttpResult.Err(409, $"junction connects a wide road (>44m width guard; pass force=true to override): {blockReason}"));
                return false;
            }

            if (req.Query.TryGetValue("dryRun", out string dr) && string.Equals(dr, "true", StringComparison.OrdinalIgnoreCase))
            {
                req.Tcs.TrySetResult(HttpResult.Ok(string.Format(
                    CultureInfo.InvariantCulture,
                    "{{\"dryRun\":true,\"node\":\"{0}:{1}\",\"prefab\":\"{2}\",\"roadEdges\":{3},\"maxRoadWidth\":{4:F1},\"connectedRoads\":{5}}}",
                    node.Index, node.Version, HttpResult.JsonEscape(prefab.name), roadEdges, maxW, roadsJson)));
                return false;
            }

            m_TargetNode = node;
            m_TargetOriginalObject = FindAttachedRoundabout(node);
            m_PendingPrefabEntity = prefabEntity;
            m_PendingPrefab = prefab;
            m_ConnectedSummary = roadsJson;
            m_ActiveReq = req;
            m_Applied = false;
            m_Stage = Stage.CreateDefinitions;
            m_PreviousTool = m_ToolSystem.activeTool;
            m_ToolSystem.activeTool = this;
            return true;
        }

        private JobHandle RunCreateDefinitions(JobHandle inputDeps)
        {
            float3 pos = EntityManager.GetComponentData<Node>(m_TargetNode).m_Position;
            Entity origEnt = m_TargetOriginalObject != Entity.Null ? m_TargetOriginalObject : m_TargetNode;

            var cps = new NativeList<ControlPoint>(1, Allocator.TempJob);
            cps.Add(new ControlPoint
            {
                m_Position = pos,
                m_HitPosition = pos,
                m_Rotation = quaternion.identity,
                m_OriginalEntity = origEnt,
                m_SnapPriority = new float2(100f, 100f),
            });
            var att = new NativeReference<AttachmentData>(Allocator.TempJob);
            Entity theme = m_CityConfig != null ? m_CityConfig.defaultTheme : Entity.Null;
            bool lht = m_CityConfig != null && m_CityConfig.leftHandTraffic;

            inputDeps = base.CreateDefinitions(
                m_PendingPrefabEntity,
                Entity.Null,
                Entity.Null,
                Entity.Null,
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
                Snap.NetNode | Snap.ExistingGeometry,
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

        private void CheckNodeRoads(Entity node, out bool exceedsSafeWidth, out string reason, out float maxW, out int roadEdges, out string json)
        {
            exceedsSafeWidth = false;
            reason = "";
            maxW = 0f;
            roadEdges = 0;
            var sb = new StringBuilder("[");
            DynamicBuffer<ConnectedEdge> ces = EntityManager.GetBuffer<ConnectedEdge>(node);
            bool first = true;
            for (int i = 0; i < ces.Length; i++)
            {
                Entity edge = ces[i].m_Edge;
                if (!EntityManager.Exists(edge) || !EntityManager.HasComponent<PrefabRef>(edge)) continue;
                Entity ep = EntityManager.GetComponentData<PrefabRef>(edge).m_Prefab;
                if (!EntityManager.HasComponent<RoadData>(ep)) continue;
                roadEdges++;
                PrefabBase pb = m_PrefabSystem.GetPrefab<PrefabBase>(ep);
                string ename = pb != null ? pb.name : "unknown";
                float width = EntityManager.HasComponent<NetGeometryData>(ep)
                    ? EntityManager.GetComponentData<NetGeometryData>(ep).m_DefaultWidth
                    : 0f;
                if (width > maxW) maxW = width;
                if (width > 44f)
                {
                    exceedsSafeWidth = true;
                    reason = $"edge '{ename}' width={width:F1}m";
                }
                if (!first) sb.Append(',');
                first = false;
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"{0} ({1:F0}m)\"", HttpResult.JsonEscape(ename), width);
            }
            sb.Append(']');
            json = sb.ToString();
        }

        private Entity FindAttachedRoundabout(Entity node)
        {
            if (!EntityManager.HasBuffer<Game.Objects.SubObject>(node)) return Entity.Null;
            DynamicBuffer<Game.Objects.SubObject> subs = EntityManager.GetBuffer<Game.Objects.SubObject>(node);
            for (int i = 0; i < subs.Length; i++)
            {
                Entity so = subs[i].m_SubObject;
                if (!EntityManager.Exists(so) || !EntityManager.HasComponent<PrefabRef>(so)) continue;
                Entity pref = EntityManager.GetComponentData<PrefabRef>(so).m_Prefab;
                if (EntityManager.HasComponent<NetObjectData>(pref))
                {
                    NetObjectData nod = EntityManager.GetComponentData<NetObjectData>(pref);
                    if ((nod.m_Categories & NetObjectCategories.Roundabout) != 0)
                        return so;
                }
            }
            return Entity.Null;
        }

        private bool TryFindRoundaboutPrefab(string name, out Entity entity, out PrefabBase prefab)
        {
            entity = Entity.Null;
            prefab = null;
            using NativeArray<Entity> entities = m_RoundaboutPrefabQuery.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                NetObjectData nod = EntityManager.GetComponentData<NetObjectData>(e);
                if ((nod.m_Categories & NetObjectCategories.Roundabout) == 0) continue;
                PrefabBase pb = m_PrefabSystem.GetPrefab<PrefabBase>(e);
                if (pb != null && string.Equals(pb.name, name, StringComparison.OrdinalIgnoreCase))
                {
                    entity = e;
                    prefab = pb;
                    return true;
                }
            }
            return false;
        }

        private bool TryGetNode(Dictionary<string, string> q, out Entity node, out HttpResult err)
        {
            node = Entity.Null;
            err = null;
            if (!q.TryGetValue("index", out string sIdx) || !q.TryGetValue("version", out string sVer)
                || !int.TryParse(sIdx, out int idx) || !int.TryParse(sVer, out int ver))
            {
                err = HttpResult.Err(400, "provide ?index=<int>&version=<int> of a road node");
                return false;
            }
            Entity cand = new Entity { Index = idx, Version = ver };
            if (!EntityManager.Exists(cand) || !EntityManager.HasComponent<Node>(cand) || !EntityManager.HasComponent<ConnectedEdge>(cand))
            {
                err = HttpResult.Err(404, $"{idx}:{ver} is not an existing road junction");
                return false;
            }
            if (EntityManager.HasComponent<Temp>(cand) || EntityManager.HasComponent<Deleted>(cand))
            {
                err = HttpResult.Err(409, $"{idx}:{ver} is temporary/deleted");
                return false;
            }
            node = cand;
            return true;
        }

        private string CollectErrors()
        {
            var list = new List<string>();
            using NativeArray<Entity> icons = m_TempErrorQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < icons.Length; i++)
            {
                Entity owner = EntityManager.GetComponentData<Owner>(icons[i]).m_Owner;
                if (!EntityManager.Exists(owner) || !EntityManager.HasComponent<Temp>(owner)) continue;
                Entity prefab = EntityManager.GetComponentData<PrefabRef>(icons[i]).m_Prefab;
                if (!EntityManager.HasComponent<ToolErrorData>(prefab)) continue;
                string s = EntityManager.GetComponentData<ToolErrorData>(prefab).m_Error.ToString();
                if (!list.Contains(s)) list.Add(s);
            }
            return list.Count > 0 ? string.Join(", ", list) : "unknown validation block";
        }

        private void CompleteActive(HttpResult res)
        {
            m_ActiveReq?.Tcs.TrySetResult(res);
            m_ActiveReq = null;
        }

        private void FailActive(int status, string msg)
        {
            CompleteActive(HttpResult.Err(status, msg));
        }

        private void Deactivate()
        {
            m_Stage = Stage.Idle;
            m_PendingPrefab = null;
            m_PendingPrefabEntity = Entity.Null;
            m_TargetNode = Entity.Null;
            m_TargetOriginalObject = Entity.Null;
            if (m_ToolSystem.activeTool == this)
                m_ToolSystem.activeTool = m_PreviousTool ?? m_DefaultToolSystem;
            m_PreviousTool = null;
        }

        private static float GetFloat(Dictionary<string, string> q, string k, float def) =>
            q.TryGetValue(k, out string s) && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;
    }
}
