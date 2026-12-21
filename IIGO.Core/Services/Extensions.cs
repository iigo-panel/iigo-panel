using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace IIGO.Services
{
    internal static class Extensions
    {
        // https://codereview.stackexchange.com/a/219223/274517
        public static List<(int from, int to)> Ranges(List<int> nums)
        {
            nums = nums.OrderBy(a => a).Distinct().ToList();

            var ranges = new List<(int from, int to)>();

            var start = 0;
            while (start < nums.Count)
            {
                var end = start + 1;   // the range is from [start, end).

                while (end < nums.Count && nums[end - 1] + 1 == nums[end])
                {
                    end++;
                }

                ranges.Add((nums[start], nums[end - 1]));
                start = end;   // continue after the current range
            }

            return ranges;
        }

        public static string RangeStr(List<(int from, int to)> ranges)
        {
            var parts = new List<string>();

            foreach (var (from, to) in ranges)
            {
                if (from == to)
                {
                    parts.Add(from.ToString());
                }
                else
                {
                    parts.Add(@from + "-" + to);
                }
            }

            return string.Join(", ", parts);
        }

        public static string MapPath(this AppDomain domain, string path)
        {
            ArgumentNullException.ThrowIfNull(domain);
            ArgumentNullException.ThrowIfNull(path);

            // "~\Data\cpdata.db" or "~/Data/cpdata.db", relative to the app folder
            if (!path.StartsWith("~\\") && !path.StartsWith("~/"))
                return path;

            var relative = path[2..].Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            return Path.Combine(domain.BaseDirectory, relative);
        }
    }
}
