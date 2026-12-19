using System.Collections.Concurrent;

namespace Bloxstrap
{
    public static class GlobalCache
    {
        public static readonly ConcurrentDictionary<string, string?> ServerLocation = new();
    }
}
