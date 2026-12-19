using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Ink_Canvas.Helpers
{
    internal static class FrameworkCompatibility
    {
        [DllImport("kernel32.dll")]
        internal static extern long GetTickCount64();

        internal static int ProcessId => Process.GetCurrentProcess().Id;

        internal static string ProcessPath => Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MoveFileEx(string source, string destination, int flags);

        internal static void MoveReplacing(string source, string destination)
        {
            const int replaceExisting = 1;
            if (!MoveFileEx(source, destination, replaceExisting))
            {
                var error = new Win32Exception(Marshal.GetLastWin32Error());
                throw new IOException(error.Message, error);
            }
        }

        internal static TValue GetValueOrDefault<TKey, TValue>(this Dictionary<TKey, TValue> items, TKey key, TValue fallback = default)
            => items.TryGetValue(key, out var value) ? value : fallback;

        internal static bool TryAdd<TKey, TValue>(this Dictionary<TKey, TValue> items, TKey key, TValue value)
        {
            if (items.ContainsKey(key)) return false;
            items.Add(key, value);
            return true;
        }

        internal static bool Remove<TKey, TValue>(this Dictionary<TKey, TValue> items, TKey key, out TValue value)
            => items.TryGetValue(key, out value) && items.Remove(key);

        internal static byte[] Sha256(byte[] bytes)
        {
            using var hash = SHA256.Create();
            return hash.ComputeHash(bytes);
        }

        internal static string ToHexString(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "");

        internal static bool IsPathFullyQualified(string path)
        {
            bool IsSeparator(char value) => value == '\\' || value == '/';
            return path.Length >= 2 && IsSeparator(path[0]) && IsSeparator(path[1]) ||
                   path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && IsSeparator(path[2]);
        }
    }

    internal sealed class ReferenceEqualityComparer : IEqualityComparer<object>
    {
        internal static readonly ReferenceEqualityComparer Instance = new ReferenceEqualityComparer();

        bool IEqualityComparer<object>.Equals(object left, object right) => ReferenceEquals(left, right);
        int IEqualityComparer<object>.GetHashCode(object value) => RuntimeHelpers.GetHashCode(value);
    }
}
