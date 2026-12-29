using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// Remembers something about an object for as long as the object lives. Stands in for ConditionalWeakTable, which
    /// hands out freed memory once in a while on Unity's Mono.
    /// </summary>
    public sealed class WeakMap<TKey, TValue> where TKey : class where TValue : class
    {
        private sealed class Entry
        {
            public WeakReference<TKey> Key;
            public TValue Value;
        }

        private const int FirstSweep = 1024;

        private readonly Dictionary<int, List<Entry>> _entries = new Dictionary<int, List<Entry>>();
        private readonly object _lock = new object();
        private int _count;
        private int _sweepAt = FirstSweep;

        /// <summary>Those of dead objects included, until the next sweep.</summary>
        public int Count
        {
            get { lock (_lock) return _count; }
        }

        public bool TryGetValue(TKey key, out TValue value)
        {
            lock (_lock)
            {
                var entry = Find(key);
                value = entry?.Value;
                return entry != null;
            }
        }

        public TValue GetValue(TKey key, Func<TKey, TValue> create)
        {
            lock (_lock)
            {
                var entry = Find(key);
                if (entry != null)
                    return entry.Value;
                var value = create(key);
                Add(key, value);
                return value;
            }
        }

        public void Set(TKey key, TValue value)
        {
            lock (_lock)
            {
                var entry = Find(key);
                if (entry != null)
                    entry.Value = value;
                else
                    Add(key, value);
            }
        }

        private Entry Find(TKey key)
        {
            List<Entry> sameHash;
            if (!_entries.TryGetValue(RuntimeHelpers.GetHashCode(key), out sameHash))
                return null;
            foreach (var entry in sameHash)
            {
                TKey alive;
                if (entry.Key.TryGetTarget(out alive) && ReferenceEquals(alive, key))
                    return entry;
            }

            return null;
        }

        private void Add(TKey key, TValue value)
        {
            if (_count >= _sweepAt)
                Sweep();
            int hash = RuntimeHelpers.GetHashCode(key);
            List<Entry> sameHash;
            if (!_entries.TryGetValue(hash, out sameHash))
                _entries[hash] = sameHash = new List<Entry>(1);
            sameHash.Add(new Entry { Key = new WeakReference<TKey>(key), Value = value });
            _count++;
        }

        private void Sweep()
        {
            _count = 0;
            foreach (int hash in new List<int>(_entries.Keys))
            {
                var sameHash = _entries[hash];
                sameHash.RemoveAll(entry => !entry.Key.TryGetTarget(out _));
                if (sameHash.Count == 0)
                    _entries.Remove(hash);
                _count += sameHash.Count;
            }

            _sweepAt = Math.Max(FirstSweep, _count * 2);
        }
    }
}
