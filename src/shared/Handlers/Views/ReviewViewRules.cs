using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Revit-free rules of create_review_view: the request, the section box around the elements and the camera that
    /// looks at it. Lengths are feet, as Revit stores them, except where a name ends in Mm.
    /// </summary>
    public static class ReviewViewRules
    {
        public const string DefaultViewName = "MCP Review";
        public const int MaxElements = 2000;
        public const double DefaultPadMm = 600;
        public const double MaxPadMm = 20000;
        public const int DefaultContextTransparency = 60;
        private const double MmPerFoot = 304.8;

        // From the south-east, above: the direction Revit's default 3D view looks in.
        private static readonly Vector DefaultDirection = new Vector(-1, 1, -1);
        private static readonly char[] ForbiddenNameCharacters = "{}[]:\\|;<>?`~".ToCharArray();

        public readonly struct Vector
        {
            public Vector(double x, double y, double z) { X = x; Y = y; Z = z; }
            public double X { get; }
            public double Y { get; }
            public double Z { get; }
            public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
            public Vector Normalized => new Vector(X / Length, Y / Length, Z / Length);
            public static Vector operator +(Vector a, Vector b) => new Vector(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
            public static Vector operator -(Vector a, Vector b) => new Vector(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            public static Vector operator *(Vector a, double k) => new Vector(a.X * k, a.Y * k, a.Z * k);
            public double Dot(Vector o) => X * o.X + Y * o.Y + Z * o.Z;
        }

        public readonly struct Box
        {
            public Box(Vector min, Vector max) { Min = min; Max = max; }
            public Vector Min { get; }
            public Vector Max { get; }
            public Vector Center => (Min + Max) * 0.5;
            public double Diagonal => (Max - Min).Length;
        }

        /// <summary>Where the camera stands and how it is held. Forward points from the eye at the elements.</summary>
        public readonly struct Camera
        {
            public Camera(Vector eye, Vector up, Vector forward) { Eye = eye; Up = up; Forward = forward; }
            public Vector Eye { get; }
            public Vector Up { get; }
            public Vector Forward { get; }
        }

        public sealed class Request
        {
            public IReadOnlyList<long> ElementIds { get; private set; }
            public string ViewName { get; private set; }
            public double PadMm { get; private set; }
            public bool FadeContext { get; private set; }
            public int ContextTransparency { get; private set; }
            public Vector Direction { get; private set; }
            public bool Activate { get; private set; }

            /// <summary>Reads and checks the parameters; throws ArgumentException with the reason.</summary>
            public static Request Parse(string paramsJson)
            {
                var p = JObject.Parse(string.IsNullOrWhiteSpace(paramsJson) ? "{}" : paramsJson);
                if (!(p["element_ids"] is JArray ids) || ids.Count == 0 || ids.Any(id => id.Type != JTokenType.Integer))
                    throw new ArgumentException("element_ids must be a non-empty array of integer element ids.");
                var distinct = ids.Values<long>().Distinct().ToList();
                if (distinct.Count > MaxElements)
                    throw new ArgumentException($"element_ids holds {distinct.Count} elements; at most {MaxElements} fit one review view.");

                var name = (p.Value<string>("view_name") ?? "").Trim();
                if (name.Length == 0) name = DefaultViewName;
                if (name.IndexOfAny(ForbiddenNameCharacters) >= 0)
                    throw new ArgumentException($"view_name cannot contain any of {new string(ForbiddenNameCharacters)}.");

                var pad = p.Value<double?>("pad_mm") ?? DefaultPadMm;
                if (pad < 0 || pad > MaxPadMm) throw new ArgumentException($"pad_mm must be between 0 and {MaxPadMm}.");

                var context = (p.Value<string>("context") ?? "fade").Trim().ToLowerInvariant();
                if (context != "fade" && context != "normal") throw new ArgumentException("context must be 'fade' or 'normal'.");

                var transparency = p.Value<int?>("context_transparency") ?? DefaultContextTransparency;
                if (transparency < 0 || transparency > 100) throw new ArgumentException("context_transparency must be between 0 and 100.");

                return new Request
                {
                    ElementIds = distinct,
                    ViewName = name,
                    PadMm = pad,
                    FadeContext = context == "fade",
                    ContextTransparency = transparency,
                    Direction = ParseDirection(p["direction"]),
                    Activate = p.Value<bool?>("activate") ?? false
                };
            }

            private static Vector ParseDirection(JToken token)
            {
                if (token == null || token.Type == JTokenType.Null) return DefaultDirection;
                if (!(token is JArray a) || a.Count != 3 || a.Any(v => v.Type != JTokenType.Integer && v.Type != JTokenType.Float))
                    throw new ArgumentException("direction must be [x, y, z]: where the camera looks, for example [-1, 1, -1].");
                var direction = new Vector(a[0].Value<double>(), a[1].Value<double>(), a[2].Value<double>());
                if (direction.Length < 1e-9) throw new ArgumentException("direction cannot be [0, 0, 0].");
                return direction;
            }
        }

        /// <summary>The box around every given box, grown by the pad on each side.</summary>
        public static Box SectionBox(IEnumerable<Box> boxes, double padMm)
        {
            var list = boxes.ToList();
            if (list.Count == 0) throw new ArgumentException("At least one box is required.", nameof(boxes));
            var pad = new Vector(1, 1, 1) * (padMm / MmPerFoot);
            var min = new Vector(list.Min(b => b.Min.X), list.Min(b => b.Min.Y), list.Min(b => b.Min.Z));
            var max = new Vector(list.Max(b => b.Max.X), list.Max(b => b.Max.Y), list.Max(b => b.Max.Z));
            return new Box(min - pad, max + pad);
        }

        /// <summary>
        /// A camera outside the box that looks along the direction at its centre. Up is as close to +Z as the direction
        /// allows; looking straight down or up it is +Y.
        /// </summary>
        public static Camera LookAt(Box box, Vector direction)
        {
            var forward = direction.Normalized;
            var z = new Vector(0, 0, 1);
            var reference = Math.Abs(forward.Dot(z)) > 0.999 ? new Vector(0, 1, 0) : z;
            var up = (reference - forward * forward.Dot(reference)).Normalized;
            var eye = box.Center - forward * (box.Diagonal + 1);
            return new Camera(eye, up, forward);
        }

        /// <summary>The eight corners of a box.</summary>
        public static IEnumerable<Vector> Corners(Box box)
        {
            foreach (var x in new[] { box.Min.X, box.Max.X })
                foreach (var y in new[] { box.Min.Y, box.Max.Y })
                    foreach (var z in new[] { box.Min.Z, box.Max.Z })
                        yield return new Vector(x, y, z);
        }

        /// <summary>
        /// The crop rectangle, in view coordinates, that holds the given points (already in view coordinates)
        /// with a margin of <paramref name="marginRatio"/> of its longer side on each side. Z is left to the caller.
        /// </summary>
        public static (double MinX, double MinY, double MaxX, double MaxY) CropAround(IEnumerable<Vector> pointsInView, double marginRatio = 0.05)
        {
            var list = pointsInView.ToList();
            if (list.Count == 0) throw new ArgumentException("At least one point is required.", nameof(pointsInView));
            double minX = list.Min(v => v.X), maxX = list.Max(v => v.X), minY = list.Min(v => v.Y), maxY = list.Max(v => v.Y);
            var margin = Math.Max(maxX - minX, maxY - minY) * marginRatio;
            return (minX - margin, minY - margin, maxX + margin, maxY + margin);
        }

        /// <summary>Millimetres, rounded, for the response.</summary>
        public static double[] ToMm(Vector v) =>
            new[] { Math.Round(v.X * MmPerFoot), Math.Round(v.Y * MmPerFoot), Math.Round(v.Z * MmPerFoot) };
    }
}
