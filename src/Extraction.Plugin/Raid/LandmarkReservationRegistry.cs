using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;

namespace DarkwoodExtraction.Plugin.Raid
{
    /// <summary>
    /// Records which system claimed which landmark ("hvt", "shortcut_extract", "last_transmission"), so they never
    /// stack on one spot. Names are case-insensitive.
    /// </summary>
    public sealed class LandmarkReservationRegistry : ILandmarkReservationRegistry
    {
        private readonly object _lock = new object();
        private readonly Dictionary<string, string> _owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Func<string, string> _resolveId;

        /// <param name="resolveId">
        /// Optional: maps a localised landmark name to its location id, so both count as the same landmark.
        /// See <see cref="BiomeRaidSector.ResolveLandmarkId"/>.
        /// </param>
        public LandmarkReservationRegistry(Func<string, string> resolveId = null)
        {
            _resolveId = resolveId;
        }

        /// <summary>True when the landmark now belongs to the owner, including when it already did.</summary>
        public bool TryReserve(string landmarkName, string owner)
        {
            string key = Normalize(landmarkName);
            if (key.Length == 0 || string.IsNullOrEmpty(owner))
                return false;

            lock (_lock)
            {
                string current;
                if (_owners.TryGetValue(key, out current))
                    return string.Equals(current, owner, StringComparison.OrdinalIgnoreCase);
                _owners[key] = owner;
                return true;
            }
        }

        public bool IsReserved(string landmarkName)
        {
            return GetOwner(landmarkName).Length > 0;
        }

        /// <summary>The owner of a landmark, or an empty string when it is free.</summary>
        public string GetOwner(string landmarkName)
        {
            string key = Normalize(landmarkName);
            lock (_lock)
            {
                string owner;
                return key.Length > 0 && _owners.TryGetValue(key, out owner) ? owner : string.Empty;
            }
        }

        public void AddExclusion(float x, float z, float radius, string owner)
        {
            // Implemented in M3-C.
        }

        public bool IsExcluded(float x, float z, string ignoreOwner = null)
        {
            return false;
        }

        public void Clear()
        {
            lock (_lock)
                _owners.Clear();
        }

        private string Normalize(string landmarkName)
        {
            if (string.IsNullOrEmpty(landmarkName))
                return string.Empty;
            string resolved = _resolveId != null ? _resolveId(landmarkName) : landmarkName;
            return (string.IsNullOrEmpty(resolved) ? landmarkName : resolved).Trim();
        }
    }
}
