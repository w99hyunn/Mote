using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Profile;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Mote.EditorTools
{
    internal enum MobilePackage { Apk, AppBundle, Xcode }

    internal static class MobileBuild
    {
        internal static BuildTarget Target(MobilePackage format) =>
            format == MobilePackage.Xcode ? BuildTarget.iOS : BuildTarget.Android;

        internal static BuildTargetGroup Group(MobilePackage format) =>
            BuildPipeline.GetBuildTargetGroup(Target(format));

        internal static bool Installed(MobilePackage format) =>
            BuildPipeline.IsBuildTargetSupported(Group(format), Target(format)) &&
            Directory.Exists(BuildPipeline.GetPlaybackEngineDirectory(Target(format), BuildOptions.None));

        internal static string[] Scenes()
        {
            var profile = BuildProfile.GetActiveBuildProfile();
            var list = profile ? profile.GetScenesForBuild() : EditorBuildSettings.scenes;
            return list.Where(scene => scene.enabled).Select(scene => scene.path).ToArray();
        }

        internal static string OutputFolder(MobilePackage format) =>
            Path.GetFullPath(Path.Combine("Builds", format == MobilePackage.Xcode ? "iOS" : "Android",
                format.ToString()));

        internal static string Extension(MobilePackage format) =>
            format == MobilePackage.Apk ? ".apk" : format == MobilePackage.AppBundle ? ".aab" : "";

        internal static string Problem(MobilePackage format, string name, string[] scenes, bool automaticCode, bool development)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || BuildPipeline.isBuildingPlayer)
                return "편집 모드에서 컴파일 또는 빌드가 끝나면 실행할 수 있습니다.";
            if (!Installed(format)) return $"{Target(format)} Build Support를 설치하세요.";
            if (EditorUserBuildSettings.activeBuildTarget != Target(format)) return "선택한 플랫폼으로 전환하세요.";
            if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name == "." || name == ".." ||
                name.EndsWith(".") || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Any(char.IsControl) ||
                System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\.", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ||
                name.IndexOfAny("/\\:*?\"<>|".ToCharArray()) >= 0)
                return "출력 이름에 유효한 파일 이름을 입력하세요.";
            if (string.IsNullOrWhiteSpace(PlayerSettings.bundleVersion)) return "앱 버전을 입력하세요.";
            if (string.IsNullOrWhiteSpace(PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.FromBuildTargetGroup(Group(format)))))
                return "Player Settings에서 앱 식별자를 입력하세요.";
            foreach (string path in scenes)
                if (!AssetDatabase.LoadAssetAtPath<SceneAsset>(path)) return "빌드 씬을 찾을 수 없습니다: " + path;
            foreach (string scene in new[] { "Main", "System" })
                if (!scenes.Any(path => Path.GetFileNameWithoutExtension(path) == scene)) return scene + " 씬을 빌드 목록에 추가하세요.";
            if (format == MobilePackage.Xcode)
            {
                if (string.IsNullOrWhiteSpace(PlayerSettings.iOS.buildNumber)) return "iOS 빌드 번호를 입력하세요.";
                return !development && !File.Exists(MobileReleaseChecks.AppleFirebase) ? "iOS 출시용 Firebase 설정이 필요합니다." : null;
            }

            var versions = AndroidBuildVersions.instance;
            bool release = !development || format == MobilePackage.AppBundle;
            if (release && !File.Exists(MobileReleaseChecks.AndroidFirebase)) return "Android 출시용 Firebase 설정이 필요합니다.";
            string warning = versions.Warning(format, versions.Proposed(format, automaticCode));
            if (warning != null) return warning;
            if (!PlayerSettings.Android.useCustomKeystore)
                return release ? "Android 출시용 커스텀 키스토어를 사용하세요." : null;
            if (!MobileReleaseChecks.IsExternal(MobileReleaseChecks.SigningPath) || !File.Exists(MobileReleaseChecks.SigningPath) ||
                string.IsNullOrWhiteSpace(MobileReleaseChecks.KeyAlias))
                return "프로젝트 밖의 Android 키스토어 경로와 키 별칭을 확인하세요.";
            if (string.IsNullOrEmpty(MobileReleaseChecks.StorePassword) || string.IsNullOrEmpty(MobileReleaseChecks.AliasPassword))
                return "Android 서명 비밀번호를 입력하세요.";
            return null;
        }

#if UNITY_ANDROID
        // Unity 6000.6 exposes its Run Device picker and user-scoped launch only inside the Android editor module.
        private static string[] GetRunDevices()
        {
            const BindingFlags editorSetting = BindingFlags.Static | BindingFlags.NonPublic;
            string selected = (string)typeof(EditorUserBuildSettings)
                .GetProperty("androidCurrentDeploymentTargetId", editorSetting).GetValue(null);
            if (string.IsNullOrEmpty(selected) || selected == "__builtin__target_default")
            {
                // Wireless ADB can be ready before the Editor refreshes its Run Device list.
                var listing = UnityEditor.Android.ADB.GetInstance().Run(new[] { "devices" }, "Android 기기 확인");
                var online = listing.Split('\n')
                    .Select(line => line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                    .Where(fields => fields.Length == 2 && fields[1] == "device")
                    .Select(fields => fields[0]).ToArray();
                if (online.Length == 1) return online;
            }
            var module = typeof(UnityEditor.Android.ADB).Assembly;
            var tools = module.GetType("UnityEditor.Android.AndroidDeployTools", true);
            var context = tools.GetMethod("GetContext", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
            var getTargets = context.GetType().GetMethod("Get").MakeGenericMethod(typeof(System.Collections.IList));
            var targets = (System.Collections.IList)getTargets.Invoke(context, new object[] { "DeploymentTargets" });
            if (targets.Count == 0) throw new InvalidOperationException("Unity Run Device에서 실행할 기기를 선택하세요.");
            var id = targets[0].GetType().GetField("id");
            return targets.Cast<object>().Select(target => (string)id.GetValue(target)).ToArray();
        }

        private static void InstallAndLaunch(string apk, string package, string[] devices)
        {
            var adb = UnityEditor.Android.ADB.GetInstance();
            var deviceType = typeof(UnityEditor.Android.AndroidDevice);
            var optionsType = deviceType.Assembly.GetType("UnityEditor.Android.AndroidApplicationLaunchOptions", true);
            var launchOptions = Activator.CreateInstance(optionsType, true);
            optionsType.GetField("UserId").SetValue(launchOptions, "0");
            var launch = deviceType.GetMethod("Launch", BindingFlags.Instance | BindingFlags.NonPublic,
                null, new[] { typeof(string), typeof(string), optionsType }, null);

            foreach (var serial in devices)
            {
                adb.Run(new[] { "-s", serial, "install", "-r", "-d", "--user", "0", "\"" + apk + "\"" }, "기본 사용자에 APK 설치");
                string component = adb.Run(new[] { "-s", serial, "shell", "cmd", "package", "resolve-activity",
                    "--components", "--user", "0", "-a", "android.intent.action.MAIN", "-c",
                    "android.intent.category.LAUNCHER", "-p", package }, "런처 화면 확인").Trim();
                if (!component.StartsWith(package + "/", StringComparison.Ordinal) || component.Any(char.IsWhiteSpace))
                    throw new InvalidOperationException($"기본 사용자에서 {package}의 런처 화면을 찾을 수 없습니다.");

                var device = new UnityEditor.Android.AndroidDevice(adb, serial);
                string result = (string)launch.Invoke(device, new object[] { package, component.Substring(package.Length + 1), launchOptions });
                if (result.Contains("Error:") || result.Contains("Exception"))
                    throw new InvalidOperationException(result);
            }
        }
#endif

        internal static BuildReport Run(MobilePackage format, string name, bool development, bool launch, bool automaticCode)
        {
            var scenes = Scenes();
            string problem = Problem(format, name, scenes, automaticCode, development);
            if (problem != null) throw new InvalidOperationException(problem);
            if (launch && format != MobilePackage.Apk) throw new InvalidOperationException("기기 실행은 APK에서 지원합니다.");
#if UNITY_ANDROID
            var devices = launch ? GetRunDevices() : Array.Empty<string>();
#endif
            var root = OutputFolder(format);
            var stem = name + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string path = Path.Combine(root, stem + Extension(format));
            for (int i = 2; Directory.Exists(path) || File.Exists(path); i++)
                path = Path.Combine(root, $"{stem}-{i}{Extension(format)}");
            Directory.CreateDirectory(root);
            var options = new BuildPlayerOptions
            {
                target = Target(format),
                targetGroup = Group(format),
                locationPathName = path,
                scenes = scenes,
                options = development ? BuildOptions.Development : BuildOptions.None
            };
            if (format == MobilePackage.Xcode) return BuildPipeline.BuildPlayer(options);

            bool bundle = EditorUserBuildSettings.buildAppBundle;
            bool export = EditorUserBuildSettings.exportAsGoogleAndroidProject;
            var versions = AndroidBuildVersions.instance;
            string package = AndroidBuildVersions.Package;
            int previous = PlayerSettings.Android.bundleVersionCode;
            int code = versions.Proposed(format, automaticCode);
            bool succeeded = false;
            string originalStore = PlayerSettings.Android.keystoreName;
            string originalAlias = PlayerSettings.Android.keyaliasName;
            string originalStorePassword = PlayerSettings.Android.keystorePass;
            string originalAliasPassword = PlayerSettings.Android.keyaliasPass;
            try
            {
                if (PlayerSettings.Android.useCustomKeystore)
                {
                    PlayerSettings.Android.keystorePass = MobileReleaseChecks.StorePassword;
                    PlayerSettings.Android.keyaliasPass = MobileReleaseChecks.AliasPassword;
                    PlayerSettings.Android.keystoreName = MobileReleaseChecks.SigningPath;
                    PlayerSettings.Android.keyaliasName = MobileReleaseChecks.KeyAlias;
                }
                EditorUserBuildSettings.exportAsGoogleAndroidProject = false;
                EditorUserBuildSettings.buildAppBundle = format == MobilePackage.AppBundle;
                if (format == MobilePackage.AppBundle) PlayerSettings.Android.bundleVersionCode = code;
                var report = BuildPipeline.BuildPlayer(options);
                succeeded = report != null && report.summary.result == BuildResult.Succeeded;
                if (succeeded)
                {
                    if (format == MobilePackage.AppBundle) versions.Record(package, code);
#if UNITY_ANDROID
                    if (launch) InstallAndLaunch(report.summary.outputPath, package, devices);
#endif
                }
                return report;
            }
            finally
            {
                if (!succeeded && format == MobilePackage.AppBundle) PlayerSettings.Android.bundleVersionCode = previous;
                EditorUserBuildSettings.buildAppBundle = bundle;
                EditorUserBuildSettings.exportAsGoogleAndroidProject = export;
                PlayerSettings.Android.keystoreName = originalStore;
                PlayerSettings.Android.keyaliasName = originalAlias;
                PlayerSettings.Android.keystorePass = originalStorePassword;
                PlayerSettings.Android.keyaliasPass = originalAliasPassword;
            }
        }
    }
}
