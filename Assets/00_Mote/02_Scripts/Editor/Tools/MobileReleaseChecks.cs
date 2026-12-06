using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Mote.EditorTools
{
    internal sealed class MobileReleaseChecks : IPreprocessBuildWithReport
    {
        internal static string ProjectDirectory => Path.GetDirectoryName(Application.dataPath);
        internal static string AndroidFirebase => Path.Combine(ProjectDirectory, "Firebase", "google-services.json");
        internal static string AppleFirebase => Path.Combine(ProjectDirectory, "Firebase", "GoogleService-Info.plist");
        internal static string LocalSigningPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenFrame", "Mote", "Signing", "GooglePlayStoreKey.keystore");

        internal static string SigningPath
        {
            get
            {
                string configured = Environment.GetEnvironmentVariable("MOTE_ANDROID_KEYSTORE_PATH");
                if (!string.IsNullOrWhiteSpace(configured)) return configured;
                string projectSetting = PlayerSettings.Android.keystoreName;
                return IsExternal(projectSetting) ? projectSetting : LocalSigningPath;
            }
        }

        internal static string KeyAlias => Environment.GetEnvironmentVariable("MOTE_ANDROID_KEY_ALIAS") ?? PlayerSettings.Android.keyaliasName;
        internal static string StorePassword => Environment.GetEnvironmentVariable("MOTE_ANDROID_KEYSTORE_PASSWORD") ?? PlayerSettings.Android.keystorePass;
        internal static string AliasPassword => Environment.GetEnvironmentVariable("MOTE_ANDROID_KEY_PASSWORD") ?? PlayerSettings.Android.keyaliasPass;

        internal static bool IsExternal(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
            string relative = Path.GetRelativePath(ProjectDirectory, Path.GetFullPath(path));
            return Path.IsPathFullyQualified(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }

        public int callbackOrder => -100;

        public void OnPreprocessBuild(BuildReport report)
        {
            bool development = (report.summary.options & BuildOptions.Development) != 0;
            if (report.summary.platform == BuildTarget.Android && (!development || EditorUserBuildSettings.buildAppBundle))
            {
                if (!File.Exists(AndroidFirebase))
                    throw new BuildFailedException("Firebase/google-services.json이 필요합니다. Android 출시 빌드에서 푸시 설정을 확인하세요.");
                if (!PlayerSettings.Android.useCustomKeystore || !IsExternal(PlayerSettings.Android.keystoreName) ||
                    !File.Exists(PlayerSettings.Android.keystoreName))
                    throw new BuildFailedException("Android 출시 빌드에는 프로젝트 밖의 서명 키스토어가 필요합니다.");
            }
            if (report.summary.platform == BuildTarget.iOS && !development && !File.Exists(AppleFirebase))
                throw new BuildFailedException("Firebase/GoogleService-Info.plist가 필요합니다. iOS 출시 빌드에서 푸시 설정을 확인하세요.");
        }
    }
}
