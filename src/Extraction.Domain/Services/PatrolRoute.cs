using System;
using System.Collections.Generic;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>A closed walk through the sector. Distances run on past the first round, so they only ever grow.</summary>
    public sealed class PatrolRoute
    {
        private readonly float[] _x;
        private readonly float[] _z;
        /// <summary>The way from the first point to each point; one entry more than points, for the way back to the first.</summary>
        private readonly float[] _at;
        private readonly List<float> _stops = new List<float>();

        /// <param name="points">Walkable points; the last one connects to the first.</param>
        /// <param name="stops">Indexes of the points where the group rests.</param>
        public PatrolRoute(IReadOnlyList<KeyValuePair<float, float>> points, IEnumerable<int> stops)
        {
            if (points == null || points.Count < 2)
                throw new ArgumentException("A route needs two points.", nameof(points));
            int count = points.Count;
            _x = new float[count];
            _z = new float[count];
            _at = new float[count + 1];
            for (int i = 0; i < count; i++)
            {
                _x[i] = points[i].Key;
                _z[i] = points[i].Value;
            }

            for (int i = 0; i < count; i++)
            {
                float dx = _x[(i + 1) % count] - _x[i];
                float dz = _z[(i + 1) % count] - _z[i];
                _at[i + 1] = _at[i] + (float)Math.Sqrt(dx * dx + dz * dz);
            }

            if (Length <= 0f)
                throw new ArgumentException("A route needs some length.", nameof(points));
            foreach (int stop in stops ?? new int[0])
            {
                if (stop >= 0 && stop < count && !_stops.Contains(_at[stop]))
                    _stops.Add(_at[stop]);
            }

            _stops.Sort();
        }

        /// <summary>To the last point and back the same way, with a stop at either end.</summary>
        public static PatrolRoute ThereAndBack(IReadOnlyList<KeyValuePair<float, float>> way)
        {
            if (way == null)
                throw new ArgumentNullException(nameof(way));
            var points = new List<KeyValuePair<float, float>>(way);
            for (int i = way.Count - 2; i > 0; i--)
                points.Add(way[i]);
            return new PatrolRoute(points, new[] { 0, way.Count - 1 });
        }

        /// <summary>One full round.</summary>
        public float Length
        {
            get { return _at[_at.Length - 1]; }
        }

        public void PointAt(float distance, out float x, out float z)
        {
            float d = Wrap(distance);
            int i = Array.BinarySearch(_at, d);
            if (i < 0)
                i = ~i - 1;
            i = Math.Max(0, Math.Min(i, _x.Length - 1));
            int next = (i + 1) % _x.Length;
            float leg = _at[i + 1] - _at[i];
            float share = leg > 0f ? (d - _at[i]) / leg : 0f;
            x = _x[i] + (_x[next] - _x[i]) * share;
            z = _z[i] + (_z[next] - _z[i]) * share;
        }

        /// <summary>The next stop strictly behind the given distance. Infinite without stops.</summary>
        public float NextStop(float distance)
        {
            if (_stops.Count == 0)
                return float.PositiveInfinity;
            // A hair of tolerance, or rounding would return the stop the group stands on.
            const float same = 0.5f;
            float d = Wrap(distance);
            foreach (float stop in _stops)
            {
                if (stop > d + same)
                    return distance + stop - d;
            }

            return distance + Length - d + _stops[0];
        }

        /// <summary>Where on the given stretch of the route a position is closest, and how far off the route it is.</summary>
        public float Nearest(float x, float z, float from, float to, out float offRoute)
        {
            const float step = 20f;
            float best = from;
            float bestSquare = float.PositiveInfinity;
            for (float d = from; d <= to; d += step)
            {
                float px, pz;
                PointAt(d, out px, out pz);
                float square = (px - x) * (px - x) + (pz - z) * (pz - z);
                if (square < bestSquare)
                {
                    bestSquare = square;
                    best = d;
                }
            }

            offRoute = (float)Math.Sqrt(bestSquare);
            return best;
        }

        /// <summary>The same walk the other way round. A distance d on this route is Length - d on the other.</summary>
        public PatrolRoute Reversed()
        {
            int count = _x.Length;
            var points = new List<KeyValuePair<float, float>>(count);
            var stops = new List<int>();
            for (int i = 0; i < count; i++)
            {
                // Point 0 stays first, so the distances mirror exactly.
                int source = (count - i) % count;
                points.Add(new KeyValuePair<float, float>(_x[source], _z[source]));
                if (_stops.Contains(_at[source]))
                    stops.Add(i);
            }

            return new PatrolRoute(points, stops);
        }

        private float Wrap(float distance)
        {
            float d = distance % Length;
            return d < 0f ? d + Length : d;
        }
    }

    /// <summary>How far a group has come on its route, and how long it still rests.</summary>
    public sealed class PatrolMarch
    {
        private readonly Random _rng;
        private readonly float _minRest;
        private readonly float _maxRest;

        public PatrolMarch(PatrolRoute route, Random rng, float minRestSeconds, float maxRestSeconds)
        {
            Route = route ?? throw new ArgumentNullException(nameof(route));
            _rng = rng ?? throw new ArgumentNullException(nameof(rng));
            _minRest = minRestSeconds;
            _maxRest = Math.Max(minRestSeconds, maxRestSeconds);
            NextStop = route.NextStop(0f);
        }

        public PatrolRoute Route { get; private set; }
        public float Progress { get; private set; }
        public float NextStop { get; private set; }
        public float RestLeft { get; private set; }

        public bool IsResting
        {
            get { return RestLeft > 0f; }
        }

        public void Rest(float deltaTime)
        {
            RestLeft = Math.Max(0f, RestLeft - deltaTime);
        }

        /// <summary>Keeps a resting group at its stop for at least this long. Does nothing on the move.</summary>
        public void StayAtLeast(float seconds)
        {
            if (IsResting)
                RestLeft = Math.Max(RestLeft, seconds);
        }

        /// <summary>Halts the group where it is for at least this long, also between two stops.</summary>
        public void Halt(float seconds)
        {
            RestLeft = Math.Max(RestLeft, seconds);
        }

        /// <summary>Moves the group forward, never back and never past the next stop. True when it arrives there.</summary>
        public bool AdvanceTo(float progress, float arrivalRadius = 0f)
        {
            if (IsResting)
                return false;
            // Compared with the stop first: a group may already stand within the radius and get no closer.
            if (progress < NextStop - arrivalRadius)
            {
                Progress = Math.Max(Progress, progress);
                return false;
            }

            Progress = NextStop;
            NextStop = Route.NextStop(Progress);
            RestLeft = _minRest + (float)_rng.NextDouble() * (_maxRest - _minRest);
            return true;
        }

        /// <summary>For a way that turned out to be blocked.</summary>
        public void TurnBack()
        {
            float at = Progress % Route.Length;
            Route = Route.Reversed();
            Progress = Route.Length - at;
            NextStop = Route.NextStop(Progress);
            RestLeft = 0f;
        }
    }
}
