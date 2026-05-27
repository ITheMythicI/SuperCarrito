using System;
using System.Collections.Generic;
using System.Drawing;

namespace ProyectoProgramables
{
    internal sealed class PathSegment
    {
        public PathSegment(PointF start, PointF end, double angleDegrees, double centimeters)
        {
            Start = start;
            End = end;
            AngleDegrees = angleDegrees;
            Centimeters = centimeters;
        }

        public PointF Start { get; private set; }
        public PointF End { get; private set; }
        public double AngleDegrees { get; private set; }
        public double Centimeters { get; private set; }
    }

    internal static class PathPlanner
    {
        public static List<PointF> BuildPreview(IList<Point> points)
        {
            var result = new List<PointF>();
            if (points == null || points.Count == 0) return result;
            if (points.Count < 3)
            {
                foreach (var p in points) result.Add(p);
                return result;
            }

            for (int i = 0; i < points.Count - 1; i++)
            {
                var p0 = points[Math.Max(i - 1, 0)];
                var p1 = points[i];
                var p2 = points[i + 1];
                var p3 = points[Math.Min(i + 2, points.Count - 1)];

                for (int step = 0; step < 12; step++)
                {
                    float t = step / 12f;
                    result.Add(CatmullRom(p0, p1, p2, p3, t));
                }
            }

            result.Add(points[points.Count - 1]);
            return result;
        }

        public static List<PathSegment> BuildSegments(IList<Point> points, double pixelsPerCentimeter, double minimumStepCm)
        {
            var preview = BuildPreview(points);
            var sampled = Resample(preview, pixelsPerCentimeter * minimumStepCm);
            var segments = new List<PathSegment>();

            for (int i = 1; i < sampled.Count; i++)
            {
                var prev = sampled[i - 1];
                var cur = sampled[i];
                double dx = cur.X - prev.X;
                double dy = -(cur.Y - prev.Y);
                double pixels = Math.Sqrt(dx * dx + dy * dy);
                if (pixels < 0.1) continue;

                double angle = Math.Atan2(dy, dx) * 180.0 / Math.PI;
                segments.Add(new PathSegment(prev, cur, angle, pixels / pixelsPerCentimeter));
            }

            return segments;
        }

        private static List<PointF> Resample(IList<PointF> points, double minimumDistancePixels)
        {
            var result = new List<PointF>();
            if (points == null || points.Count == 0) return result;

            result.Add(points[0]);
            var last = points[0];
            double carry = 0;

            for (int i = 1; i < points.Count; i++)
            {
                var cur = points[i];
                double dx = cur.X - last.X;
                double dy = cur.Y - last.Y;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist + carry >= minimumDistancePixels)
                {
                    result.Add(cur);
                    last = cur;
                    carry = 0;
                }
                else
                {
                    carry += dist;
                }
            }

            var lastPoint = result[result.Count - 1];
            var finalPoint = points[points.Count - 1];
            if (Math.Abs(lastPoint.X - finalPoint.X) > 0.01f || Math.Abs(lastPoint.Y - finalPoint.Y) > 0.01f)
            {
                result.Add(finalPoint);
            }

            return result;
        }

        private static PointF CatmullRom(PointF p0, PointF p1, PointF p2, PointF p3, float t)
        {
            float t2 = t * t;
            float t3 = t2 * t;
            float x = 0.5f * ((2 * p1.X) + (-p0.X + p2.X) * t + (2 * p0.X - 5 * p1.X + 4 * p2.X - p3.X) * t2 + (-p0.X + 3 * p1.X - 3 * p2.X + p3.X) * t3);
            float y = 0.5f * ((2 * p1.Y) + (-p0.Y + p2.Y) * t + (2 * p0.Y - 5 * p1.Y + 4 * p2.Y - p3.Y) * t2 + (-p0.Y + 3 * p1.Y - 3 * p2.Y + p3.Y) * t3);
            return new PointF(x, y);
        }
    }
}
