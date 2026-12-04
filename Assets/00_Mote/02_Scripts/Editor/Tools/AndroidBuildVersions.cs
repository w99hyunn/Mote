using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Mote.EditorTools
{
    [FilePath("ProjectSettings/MoteAndroidBuildVersions.asset", FilePathAttribute.Location.ProjectFolder)]
    internal sealed class AndroidBuildVersions : ScriptableSingleton<AndroidBuildVersions>
    {
        [Serializable]
        private sealed class Entry
        {
            public string package;
            public int lastCode;
        }

        private const int Maximum = 2_100_000_000;
        [SerializeField] private List<Entry> builds = new();

        internal static string Package => PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);
        internal int Last(string package) => builds.Find(e => e.package == package)?.lastCode ?? 0;

        internal int Proposed(MobilePackage format, bool automatic)
        {
            int configured = PlayerSettings.Android.bundleVersionCode;
            if (format != MobilePackage.AppBundle || !automatic) return configured;
            int last = Last(Package);
            return Math.Max(configured, last >= Maximum ? Maximum : last + 1);
        }

        internal string Warning(MobilePackage format, int code)
        {
            if (code < 1 || code > Maximum) return $"Android 버전 코드는 1부터 {Maximum:N0}까지 입력하세요.";
            if (format != MobilePackage.AppBundle) return null;
            int last = Last(Package);
            if (code > last) return null;
            if (last >= Maximum) return "이 앱은 Android 버전 코드 최댓값에 도달했습니다.";
            return $"이 앱의 마지막 빌드 코드는 {last}입니다. {last + 1} 이상의 번호를 사용하세요.";
        }

        internal void Record(string package, int code)
        {
            var entry = builds.Find(e => e.package == package);
            if (entry == null) builds.Add(new Entry { package = package, lastCode = code });
            else if (code > entry.lastCode) entry.lastCode = code;
            else return;
            Save(true);
        }
    }
}
