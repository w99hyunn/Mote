#if UNITY_IOS
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Callbacks;
using UnityEditor.iOS.Xcode;
using UnityEngine;

namespace Mote.EditorTools
{
    internal static class ApplePushProject
    {
        [PostProcessBuild(250)]
        private static void Configure(BuildTarget target, string path)
        {
            if (target != BuildTarget.iOS) return;
            string source = MobileReleaseChecks.AppleFirebase;
            if (!File.Exists(source))
            {
                if (File.Exists(Path.Combine(path, "GoogleService-Info.plist")))
                    throw new BuildFailedException("이전 Firebase 설정이 있는 Xcode 출력입니다. 새 폴더로 빌드하세요.");
                Debug.LogWarning("Firebase/GoogleService-Info.plist가 없어 iPhone 푸시 알림을 사용할 수 없습니다.");
                return;
            }
            ConfigureProject(path, source, PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.iOS));
        }

        internal static void ConfigureProject(string path, string source, string bundleId)
        {
            var info = new PlistDocument();
            info.ReadFromFile(source);
            if (!info.root.values.TryGetValue("BUNDLE_ID", out var id) || id.AsString() != bundleId)
                throw new BuildFailedException("Firebase의 iOS 번들 ID와 Player Settings가 다릅니다.");
            const string file = "GoogleService-Info.plist";
            File.Copy(source, Path.Combine(path, file), true);
            var appInfo = new PlistDocument();
            string appInfoPath = Path.Combine(path, "Info.plist");
            appInfo.ReadFromFile(appInfoPath);
            appInfo.root.SetBoolean("FirebaseMessagingAutoInitEnabled", false);
            appInfo.WriteToFile(appInfoPath);
            string pbx = PBXProject.GetPBXProjectPath(path);
            var project = new PBXProject();
            project.ReadFromFile(pbx);
            string main = project.GetUnityMainTargetGuid(), framework = project.GetUnityFrameworkTargetGuid();
            string reference = project.FindFileGuidByProjectPath(file);
            if (string.IsNullOrEmpty(reference)) reference = project.AddFile(file, file, PBXSourceTree.Source);
            project.AddFileToBuild(main, reference);
            string firebase = project.AddRemotePackageReferenceAtVersionUpToNextMinor("https://github.com/firebase/firebase-ios-sdk.git", "12.12.1");
            project.AddRemotePackageFrameworkToProject(framework, "FirebaseMessaging", firebase, false);
            project.AddFrameworkToProject(framework, "UserNotifications.framework", false);
            project.SetBuildProperty(framework, "CLANG_ENABLE_MODULES", "YES");
            project.AddBuildProperty(framework, "GCC_PREPROCESSOR_DEFINITIONS", "MOTE_FIREBASE_PUSH=1");
            project.AddBuildProperty(framework, "OTHER_LDFLAGS", "-ObjC");
            string entitlements = project.GetBuildPropertyForAnyConfig(main, "CODE_SIGN_ENTITLEMENTS");
            if (string.IsNullOrEmpty(entitlements)) entitlements = "Mote.entitlements";
            project.WriteToFile(pbx);
            var capabilities = new ProjectCapabilityManager(pbx, entitlements, null, main);
            capabilities.AddPushNotifications(EditorUserBuildSettings.development);
            capabilities.WriteToFile();
        }
    }
}
#endif
