#if UNITY_ANDROID
using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEngine;

namespace Mote.EditorTools
{
    internal sealed class AndroidPushResources : IPostGenerateGradleAndroidProject
    {
        [Serializable] private class Config { public Project project_info; public Client[] client; }
        [Serializable] private class Project { public string project_id, project_number; }
        [Serializable] private class Client { public Info client_info; public Key[] api_key; }
        [Serializable] private class Info { public string mobilesdk_app_id; public AndroidInfo android_client_info; }
        [Serializable] private class AndroidInfo { public string package_name; }
        [Serializable] private class Key { public string current_key; }

        public int callbackOrder => 100;
        public void OnPostGenerateGradleAndroidProject(string path)
        {
            string input = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Firebase", "google-services.json");
            string output = Path.Combine(path, "src/main/res/values/mote_firebase.xml");
            if (!File.Exists(input))
            {
                if (File.Exists(output)) File.Delete(output);
                Debug.LogWarning("Firebase/google-services.json이 없어 Android 푸시 알림을 사용할 수 없습니다.");
                return;
            }
            var config = JsonUtility.FromJson<Config>(File.ReadAllText(input));
            var package = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);
            var client = config?.client?.FirstOrDefault(c => c.client_info?.android_client_info?.package_name == package);
            XElement Value(string name, string value) => new XElement("string", new XAttribute("name", name),
                new XAttribute("translatable", "false"), !string.IsNullOrWhiteSpace(value) ? value :
                throw new BuildFailedException("Firebase 설정을 확인하세요: " + name));
            var xml = new XDocument(new XElement("resources",
                Value("google_app_id", client?.client_info?.mobilesdk_app_id),
                Value("google_api_key", client?.api_key?.FirstOrDefault()?.current_key),
                Value("gcm_defaultSenderId", config?.project_info?.project_number),
                Value("project_id", config?.project_info?.project_id)));
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            xml.Save(output);
        }
    }
}
#endif