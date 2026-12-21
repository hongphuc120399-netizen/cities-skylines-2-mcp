export interface RoutePoint {
  x: number;
  z: number;
}

export interface MetroBuildArgs {
  prefab: string;
  x1: number;
  z1: number;
  x2: number;
  z2: number;
  c1x?: number;
  c1z?: number;
  c2x?: number;
  c2z?: number;
  snap: number;
  e1: number;
  e2: number;
}

interface Direction {
  axis: "x" | "z";
  x: number;
  z: number;
  length: number;
}

const kAxisTolerance = 0.01;
const kMinimumSegmentLength = 4;
const kMaximumStraightSegmentLength = 1200;
const kQuarterCircleHandle = (4 / 3) * Math.tan(Math.PI / 8);

function directionBetween(a: RoutePoint, b: RoutePoint, leg: number): Direction {
  const dx = b.x - a.x;
  const dz = b.z - a.z;
  const length = Math.hypot(dx, dz);
  if (length < kAxisTolerance) {
    throw new Error(`Waypoints ${leg + 1} and ${leg + 2} are too close or duplicated.`);
  }

  const xAligned = Math.abs(dz) <= kAxisTolerance;
  const zAligned = Math.abs(dx) <= kAxisTolerance;
  if (xAligned === zAligned) {
    throw new Error(`Leg ${leg + 1} must follow the X or Z axis exactly; add an orthogonal waypoint instead of a diagonal.`);
  }

  return xAligned
    ? { axis: "x", x: Math.sign(dx), z: 0, length }
    : { axis: "z", x: 0, z: Math.sign(dz), length };
}

function offset(point: RoutePoint, direction: Direction, distance: number): RoutePoint {
  return { x: point.x + direction.x * distance, z: point.z + direction.z * distance };
}

/**
 * Turn an axis-aligned metro centerline into connected straight pieces and
 * tangent-continuous cubic Bezier quarter turns. This function only plans; it
 * never calls the game bridge or builds network segments.
 */
export function planOrthogonalMetroRoute(
  prefab: string,
  inputPoints: RoutePoint[],
  radiusMeters = 424,
  depthOffsetMeters = -50,
) {
  if (!prefab.trim()) throw new Error("Provide the exact subway track prefab name.");
  if (!Number.isFinite(radiusMeters) || radiusMeters < 8 || radiusMeters > 900) {
    throw new Error("The curve radius must be between 8 and 900 meters.");
  }
  if (!Number.isFinite(depthOffsetMeters) || depthOffsetMeters < -50 || depthOffsetMeters > 0) {
    throw new Error("Metro depth must be between 0 and 50 meters below terrain (elevation offset -50 to 0).");
  }
  if (inputPoints.length < 2 || inputPoints.length > 32) {
    throw new Error("Provide 2 to 32 ordered points: start, each 90-degree corner, and end.");
  }

  const points = inputPoints.map((point, index) => {
    if (!Number.isFinite(point.x) || !Number.isFinite(point.z)) {
      throw new Error(`Waypoint ${index + 1} must have finite X and Z coordinates.`);
    }
    return { x: point.x, z: point.z };
  });

  const rawDirections = points.slice(1).map((point, index) => directionBetween(points[index]!, point, index));
  const simplifiedPoints: RoutePoint[] = [points[0]!];
  for (let i = 1; i < points.length - 1; i++) {
    const incoming = rawDirections[i - 1]!;
    const outgoing = rawDirections[i]!;
    if (incoming.axis === outgoing.axis) {
      const dot = incoming.x * outgoing.x + incoming.z * outgoing.z;
      if (dot < 0) throw new Error(`Waypoint ${i + 1} reverses direction; metro routes cannot make a U-turn there.`);
      continue;
    }
    simplifiedPoints.push(points[i]!);
  }
  simplifiedPoints.push(points.at(-1)!);

  const directions = simplifiedPoints.slice(1).map((point, index) => directionBetween(simplifiedPoints[index]!, point, index));
  let expectedSegmentCount = simplifiedPoints.length - 2;
  for (let i = 0; i < directions.length; i++) {
    const trimBefore = i > 0 ? radiusMeters : 0;
    const trimAfter = i < directions.length - 1 ? radiusMeters : 0;
    const remaining = directions[i]!.length - trimBefore - trimAfter;
    if (remaining < kMinimumSegmentLength) {
      throw new Error(
        `Leg ${i + 1} is too short for ${radiusMeters} m corner radii on both ends; ` +
          `leave at least ${kMinimumSegmentLength} m of straight track or use a smaller radius.`,
      );
    }
    expectedSegmentCount += Math.ceil(remaining / kMaximumStraightSegmentLength);
  }
  if (expectedSegmentCount > 64) {
    throw new Error("The route expands to more than 64 build segments; split it into shorter plans.");
  }

  const segments: Array<{
    index: number;
    kind: "straight" | "curve90";
    start: RoutePoint;
    end: RoutePoint;
    angleDegrees?: 90;
    radiusMeters?: number;
    estimatedLengthMeters: number;
    buildArgs: MetroBuildArgs;
  }> = [];

  const addSegment = (
    kind: "straight" | "curve90",
    start: RoutePoint,
    end: RoutePoint,
    controls?: { c1: RoutePoint; c2: RoutePoint },
    estimatedLengthMeters = Math.hypot(end.x - start.x, end.z - start.z),
  ) => {
    const buildArgs: MetroBuildArgs = {
      prefab,
      x1: start.x,
      z1: start.z,
      x2: end.x,
      z2: end.z,
      snap: 8,
      e1: depthOffsetMeters,
      e2: depthOffsetMeters,
    };
    if (controls) {
      buildArgs.c1x = controls.c1.x;
      buildArgs.c1z = controls.c1.z;
      buildArgs.c2x = controls.c2.x;
      buildArgs.c2z = controls.c2.z;
    }
    segments.push({
      index: segments.length + 1,
      kind,
      start,
      end,
      ...(kind === "curve90" ? { angleDegrees: 90 as const, radiusMeters } : {}),
      estimatedLengthMeters,
      buildArgs,
    });
  };

  const addStraight = (start: RoutePoint, end: RoutePoint) => {
    const length = Math.hypot(end.x - start.x, end.z - start.z);
    if (length < kMinimumSegmentLength) return;
    const pieces = Math.ceil(length / kMaximumStraightSegmentLength);
    for (let piece = 0; piece < pieces; piece++) {
      const t0 = piece / pieces;
      const t1 = (piece + 1) / pieces;
      addSegment(
        "straight",
        { x: start.x + (end.x - start.x) * t0, z: start.z + (end.z - start.z) * t0 },
        { x: start.x + (end.x - start.x) * t1, z: start.z + (end.z - start.z) * t1 },
      );
    }
  };

  let cursor = simplifiedPoints[0]!;
  for (let cornerIndex = 1; cornerIndex < simplifiedPoints.length - 1; cornerIndex++) {
    const corner = simplifiedPoints[cornerIndex]!;
    const incoming = directions[cornerIndex - 1]!;
    const outgoing = directions[cornerIndex]!;
    const arcStart = offset(corner, incoming, -radiusMeters);
    const arcEnd = offset(corner, outgoing, radiusMeters);
    addStraight(cursor, arcStart);
    addSegment(
      "curve90",
      arcStart,
      arcEnd,
      {
        c1: offset(arcStart, incoming, kQuarterCircleHandle * radiusMeters),
        c2: offset(arcEnd, outgoing, -kQuarterCircleHandle * radiusMeters),
      },
      (Math.PI / 2) * radiusMeters,
    );
    cursor = arcEnd;
  }
  addStraight(cursor, simplifiedPoints.at(-1)!);

  return {
    planOnly: true,
    mode: "orthogonal_rounded_90",
    prefab,
    depthOffsetMeters,
    curveRadiusMeters: radiusMeters,
    normalizedWaypoints: simplifiedPoints,
    turns: simplifiedPoints.slice(1, -1).map((at) => ({ at, angleDegrees: 90, radiusMeters, estimatedArcLengthMeters: (Math.PI / 2) * radiusMeters })),
    segmentCount: segments.length,
    segments,
    clearanceCheckRequired: true,
    notes: [
      "This is a non-mutating geometry plan; no track has been built.",
      "Build segments in order with cs2_connect_road and pass each segment's buildArgs, including c1x/c1z/c2x/c2z for curve90 pieces.",
      "e1/e2 are elevation offsets below local terrain for free endpoints. Endpoints that snap to existing track or station geometry keep that network's height.",
      "Each curve is a cubic Bezier approximation of a quarter-circle with tangent-continuous 90-degree entry and exit.",
      "Before building, inspect cs2_road_graph with allNets=true along the full corridor for buried highway tunnels, utility lines/pipes, and other rail or subway tracks. This planner does not certify underground clearance.",
      "The game still validates collision and track connectivity when each segment is built.",
    ],
  };
}
