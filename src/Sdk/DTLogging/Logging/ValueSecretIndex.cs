using System;
using System.Collections.Generic;
using System.Linq;

namespace GitHub.DistributedTask.Logging
{
    /// <summary>
    /// Finds all value secrets in a line. With many secrets, scans the line once and
    /// filters candidates on their first two characters, instead of one scan per secret.
    /// </summary>
    internal sealed class ValueSecretIndex
    {
        private const int Threshold = 12;
        private readonly string[] _linear;
        private readonly Dictionary<int, string[]> _byPrefix;
        private readonly ulong[] _filter;

        public ValueSecretIndex(IEnumerable<ValueSecret> secrets)
        {
            var values = secrets.Select(x => x.m_value).ToArray();
            if (values.Length < Threshold)
            {
                _linear = values;
                return;
            }

            _linear = values.Where(x => x.Length < 2).ToArray();
            _byPrefix = values.Where(x => x.Length >= 2)
                .GroupBy(x => Key(x[0], x[1]))
                .ToDictionary(g => g.Key, g => g.ToArray());
            _filter = new ulong[1024];
            foreach (var key in _byPrefix.Keys)
            {
                var h = Hash(key);
                _filter[h >> 6] |= 1UL << h;
            }
        }

        public void AddPositions(string input, ref List<ReplacementPosition> positions)
        {
            foreach (var value in _linear)
            {
                for (var i = input.IndexOf(value, StringComparison.Ordinal); i >= 0; i = input.IndexOf(value, i + 1, StringComparison.Ordinal))
                {
                    (positions ??= new List<ReplacementPosition>()).Add(new ReplacementPosition(i, value.Length));
                }
            }

            if (_byPrefix == null)
            {
                return;
            }

            for (var i = 0; i < input.Length - 1; i++)
            {
                var key = Key(input[i], input[i + 1]);
                var h = Hash(key);
                if ((_filter[h >> 6] & (1UL << h)) == 0 || !_byPrefix.TryGetValue(key, out var candidates))
                {
                    continue;
                }

                foreach (var value in candidates)
                {
                    if (input.AsSpan(i).StartsWith(value, StringComparison.Ordinal))
                    {
                        (positions ??= new List<ReplacementPosition>()).Add(new ReplacementPosition(i, value.Length));
                    }
                }
            }
        }

        private static int Key(char a, char b) => (a << 16) | b;

        private static int Hash(int key) => ((key >> 16) * 31 ^ key) & 0xFFFF;
    }
}
