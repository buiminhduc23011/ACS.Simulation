import type { ISimMapTrajectory } from '../../../types/agv';

export interface MapPoint { x: number; y: number; }

/** Sample NURBS trajectory (degree/knotVector/weight) for read-only SVG rendering. */
export function sampleTrajectory(
  trajectory: ISimMapTrajectory | null | undefined,
  start: MapPoint,
  end: MapPoint,
  segments = 24,
): MapPoint[] {
  const points = trajectory?.controlPoints ?? [];
  if (points.length < 2) return [];
  const degreeRaw = trajectory?.degree ?? 2;
  const degree = degreeRaw <= 0 || degreeRaw >= points.length ? Math.min(2, points.length - 1) : degreeRaw;
  let knots = trajectory?.knotVector ?? [];
  const validKnots = knots.length === points.length + degree + 1 &&
    knots.every((k, i) => i === 0 || k >= knots[i - 1]);
  if (!validKnots) knots = buildClampedKnots(points.length, degree);

  const uStart = knots[degree];
  const uEnd = knots[points.length];
  if (uEnd <= uStart) return [start, end];

  const result: MapPoint[] = [];
  for (let s = 0; s <= segments; s++) {
    const u = uStart + ((uEnd - uStart) * s) / segments;
    result.push(evaluateNurbs(points, knots, degree, u, s === segments));
  }
  result[0] = start;
  result[result.length - 1] = end;
  return result;
}

function buildClampedKnots(pointCount: number, degree: number): number[] {
  const knots: number[] = new Array(degree + 1).fill(0);
  const inner = pointCount - degree - 1;
  for (let i = 1; i <= inner; i++) knots.push(i / (inner + 1));
  knots.push(...new Array(degree + 1).fill(1));
  return knots;
}

function evaluateNurbs(
  points: { x: number; y: number; weight?: number }[],
  knots: number[],
  degree: number,
  u: number,
  clampAtEnd: boolean,
): MapPoint {
  const n = points.length;
  const uu = clampAtEnd ? knots[n] : Math.max(knots[degree], u);
  let span = n - 1;
  if (!clampAtEnd) {
    for (let i = degree; i < n; i++) {
      if (uu >= knots[i] && uu < knots[i + 1]) { span = i; break; }
    }
  }
  const basis = new Array<number>(n + 1).fill(0);
  if (clampAtEnd || uu >= knots[n]) {
    basis[span] = 1;
  } else {
    for (let i = 0; i < n; i++) basis[i] = knots[i] <= uu && uu < knots[i + 1] ? 1 : 0;
  }
  for (let d = 1; d <= degree; d++) {
    for (let i = Math.max(0, span - degree); i <= span; i++) {
      let value = 0;
      const den1 = knots[i + d] - knots[i];
      if (den1 > 0) value += ((uu - knots[i]) / den1) * basis[i];
      const den2 = knots[i + d + 1] - knots[i + 1];
      if (den2 > 0) value += ((knots[i + d + 1] - uu) / den2) * basis[i + 1];
      basis[i] = value;
    }
  }
  let wx = 0, wy = 0, wsum = 0;
  for (let i = 0; i < n; i++) {
    const b = basis[i];
    if (b === 0) continue;
    const w = (points[i].weight ?? 1) > 0 ? (points[i].weight ?? 1) : 1;
    const bw = b * w;
    wx += points[i].x * bw;
    wy += points[i].y * bw;
    wsum += bw;
  }
  if (wsum <= 0) return { x: points[n - 1].x, y: points[n - 1].y };
  return { x: wx / wsum, y: wy / wsum };
}
