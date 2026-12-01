#if UNITY_IOS
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEditor.iOS.Xcode;

namespace Mote.EditorTools
{
    internal static class AppleShareProject
    {
        [PostProcessBuild(251)]
        private static void Configure(BuildTarget target, string path)
        {
            if (target != BuildTarget.iOS) return;
            string file = Path.Combine(path, "Info.plist");
            var info = new PlistDocument();
            info.ReadFromFile(file);
            const string key = "LSApplicationQueriesSchemes";
            var schemes = info.root.values.TryGetValue(key, out var existing) ? existing.AsArray() : info.root.CreateArray(key);
            if (schemes.values.Any(s => s.AsString() == "instagram-stories")) return;
            schemes.AddString("instagram-stories");
            info.WriteToFile(file);
        }
    }
}
#endif
