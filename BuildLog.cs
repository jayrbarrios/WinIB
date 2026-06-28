using System;
using System.Text;

namespace WinImageDriverIntegrator
{
    // App-wide build log buffer. The Integrate page pushes engine output here so the
    // Log page can show the same output live - and still have it after the user
    // navigates away from Integrate.
    public static class BuildLog
    {
        private static readonly StringBuilder _sb = new StringBuilder();
        private static readonly object _gate = new object();

        public static event Action<string> LineAdded;
        public static event Action Cleared;

        public static void Append(string line)
        {
            line = line ?? "";
            lock (_gate) { _sb.AppendLine(line); }
            var h = LineAdded; if (h != null) h(line);
        }

        public static void Clear()
        {
            lock (_gate) { _sb.Clear(); }
            var h = Cleared; if (h != null) h();
        }

        public static string Text
        {
            get { lock (_gate) { return _sb.ToString(); } }
        }
    }
}
