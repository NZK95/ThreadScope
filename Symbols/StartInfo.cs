using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace ThreadScope;

internal readonly record struct StartInfo(string Text, ulong Addr, ulong ModBase, string ModPath, string ModName);
