using System;
using System.Collections.Generic;
using System.Globalization;

namespace Nucleus.Gaming.Tools.HexEdit
{
    /// <summary>
    /// Parsed hexadecimal byte pattern with optional <c>??</c> single-byte wildcards.
    /// In search patterns, <c>??</c> matches any byte; in replacement patterns, <c>??</c> preserves the original byte.
    /// </summary>
    public sealed class HexPattern
    {
        public byte[] Bytes { get; }
        public bool[] IsWildcard { get; }
        public int Length => Bytes.Length;

        private HexPattern(byte[] bytes, bool[] isWildcard)
        {
            Bytes = bytes;
            IsWildcard = isWildcard;
        }

        public static HexPattern Parse(string pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                throw new ArgumentException("Hex pattern cannot be empty.", nameof(pattern));
            }

            List<byte> bytes = new List<byte>();
            List<bool> wildcards = new List<bool>();

            string trimmed = pattern.Trim();
            if (trimmed.IndexOf(' ') >= 0 || trimmed.IndexOf('\t') >= 0)
            {
                string[] tokens = trimmed.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                foreach (string token in tokens)
                {
                    if (token.Length % 2 != 0)
                    {
                        throw new FormatException($"Invalid hex token '{token}'. Each token must have an even number of characters (e.g. '48', '488B', or '??').");
                    }

                    for (int i = 0; i < token.Length; i += 2)
                    {
                        ParsePair(token.Substring(i, 2), bytes, wildcards);
                    }
                }
            }
            else
            {
                if (trimmed.Length % 2 != 0)
                {
                    throw new FormatException($"Continuous hex pattern '{trimmed}' must have an even number of characters.");
                }

                for (int i = 0; i < trimmed.Length; i += 2)
                {
                    ParsePair(trimmed.Substring(i, 2), bytes, wildcards);
                }
            }

            if (bytes.Count == 0)
            {
                throw new ArgumentException("Hex pattern produced zero bytes.", nameof(pattern));
            }

            return new HexPattern(bytes.ToArray(), wildcards.ToArray());
        }

        private static void ParsePair(string pair, List<byte> bytes, List<bool> wildcards)
        {
            if (pair == "??")
            {
                bytes.Add(0);
                wildcards.Add(true);
                return;
            }

            if (pair.IndexOf('?') >= 0)
            {
                throw new FormatException($"Partial wildcard '{pair}' is not supported. Use '??' for a full wildcard byte.");
            }

            if (!byte.TryParse(pair, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte value))
            {
                throw new FormatException($"Invalid hex byte '{pair}'.");
            }

            bytes.Add(value);
            wildcards.Add(false);
        }

        public List<int> FindMatches(byte[] data)
        {
            List<int> offsets = new List<int>();
            if (data == null || data.Length < Length)
            {
                return offsets;
            }

            int limit = data.Length - Length;
            for (int p = 0; p <= limit; p++)
            {
                bool matched = true;
                for (int i = 0; i < Length; i++)
                {
                    if (!IsWildcard[i] && Bytes[i] != data[p + i])
                    {
                        matched = false;
                        break;
                    }
                }

                if (matched)
                {
                    offsets.Add(p);
                }
            }

            return offsets;
        }

        public void Apply(byte[] data, int offset, HexPattern replacement)
        {
            if (replacement == null)
            {
                throw new ArgumentNullException(nameof(replacement));
            }

            if (replacement.Length != Length)
            {
                throw new ArgumentException($"Replacement pattern length ({replacement.Length} bytes) must match search pattern length ({Length} bytes).");
            }

            if (offset < 0 || offset + Length > data.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }

            for (int i = 0; i < Length; i++)
            {
                if (!replacement.IsWildcard[i])
                {
                    data[offset + i] = replacement.Bytes[i];
                }
            }
        }
    }
}
