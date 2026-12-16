using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Catenary wires (pure math + mesh). A wire hangs between two points as y = a*cosh((x - x0)/a) + c along the
    /// horizontal chord; a is chosen so a LEVEL span of the same length sags SagRatio * span at midspan, x0 so the curve
    /// passes through both ends (closed form, any height difference). Port of catenary_points() in powerline_v1.py.
    /// </summary>
    public static class PowerLineWires
    {
        /// <summary>One hanging wire, evaluated by t in [0, 1] along the horizontal chord.</summary>
        public readonly struct Curve
        {
            private readonly Vector3 _a, _b;
            private readonly double _hx, _hz, _span, _c, _x0, _c0;
            private readonly bool _straight;

            public Curve(Vector3 a, Vector3 b, float sagRatio)
            {
                _a = a;
                _b = b;
                _hx = b.x - a.x;
                _hz = b.z - a.z;
                _span = System.Math.Sqrt(_hx * _hx + _hz * _hz);
                _straight = _span < 1e-3 || sagRatio <= 0f;
                _c = _x0 = _c0 = 0.0;
                if (_straight) return;
                double dy = b.y - a.y;
                _c = CatenaryA(_span, sagRatio * _span);
                _x0 = _span * 0.5 - _c * Asinh(dy / (2.0 * _c * System.Math.Sinh(_span / (2.0 * _c))));
                _c0 = System.Math.Cosh(-_x0 / _c);
            }

            public Vector3 Evaluate(double t)
            {
                if (t >= 1.0) return _b;
                if (_straight) return Vector3.Lerp(_a, _b, (float)t);
                double y = _a.y + _c * (System.Math.Cosh((_span * t - _x0) / _c) - _c0);
                return new Vector3((float)(_a.x + _hx * t), (float)y, (float)(_a.z + _hz * t));
            }

            /// <summary>Analytic unit tangent: the same at a given t whichever chunk or LOD evaluates it, so seams close.</summary>
            public Vector3 Tangent(double t)
            {
                if (_straight) return (_b - _a).normalized;
                double slope = System.Math.Sinh((_span * t - _x0) / _c);   // dy/dx along the chord
                return new Vector3((float)(_hx / _span), (float)slope, (float)(_hz / _span)).normalized;
            }
        }

        /// <summary>a with a * (cosh(span / 2a) - 1) = sag (Newton from the parabola guess).</summary>
        public static double CatenaryA(double span, double sag)
        {
            double a = span * span / (8.0 * sag);
            for (int i = 0; i < 30; i++)
            {
                double u = span / (2.0 * a);
                double f = a * (System.Math.Cosh(u) - 1.0) - sag;
                double df = System.Math.Cosh(u) - 1.0 - u * System.Math.Sinh(u);
                double step = f / df;
                a -= step;
                if (System.Math.Abs(step) < 1e-9 * a) break;
            }
            return a;
        }

        /// <summary>Fills points (length segments + 1) from a to b, evenly spaced along the horizontal chord.</summary>
        public static void Catenary(Vector3 a, Vector3 b, float sagRatio, Vector3[] points)
        {
            var curve = new Curve(a, b, sagRatio);
            int n = points.Length - 1;
            for (int i = 0; i <= n; i++) points[i] = curve.Evaluate((double)i / n);
        }

        private static double Asinh(double x) => System.Math.Log(x + System.Math.Sqrt(x * x + 1.0));

        /// <summary>
        /// Appends the piece t0..t1 of a wire as a triangular prism with `segments` segments (one edge on top, so the
        /// silhouette is the same from below and the side). Positions are relative to origin. Normals are exactly radial
        /// and uv.y holds the radius: the PSX Lit "Wire" option pushes vertices out along them to a minimum screen width.
        /// </summary>
        public static void AppendWire(in Curve curve, double t0, double t1, int segments, float radius, Vector3 origin,
                                      List<Vector3> vertices, List<Vector3> normals, List<Vector2> uvs, List<int> triangles)
        {
            int start = vertices.Count;
            for (int i = 0; i <= segments; i++)
            {
                double t = t0 + (t1 - t0) * i / segments;
                Vector3 point = curve.Evaluate(t);
                Vector3 tangent = curve.Tangent(t);
                Vector3 side = Vector3.Cross(Vector3.up, tangent).normalized;
                Vector3 up = Vector3.Cross(tangent, side);
                for (int k = 0; k < 3; k++)
                {
                    float angle = k * (2f * Mathf.PI / 3f);
                    Vector3 radial = up * Mathf.Cos(angle) + side * Mathf.Sin(angle);
                    vertices.Add(point - origin + radial * radius);
                    normals.Add(radial);
                    uvs.Add(new Vector2((float)t, radius)); // PSX Lit "Wire" reads the radius from uv.y
                }
            }
            for (int i = 0; i < segments; i++)
            {
                int r0 = start + i * 3, r1 = r0 + 3;
                for (int k = 0; k < 3; k++)
                {
                    int j = (k + 1) % 3;
                    triangles.Add(r0 + k); triangles.Add(r1 + k); triangles.Add(r1 + j);
                    triangles.Add(r0 + k); triangles.Add(r1 + j); triangles.Add(r0 + j);
                }
            }
        }
    }
}
