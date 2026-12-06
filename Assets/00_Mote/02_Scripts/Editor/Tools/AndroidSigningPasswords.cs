using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using UnityEditor;

namespace Mote.EditorTools
{
    internal static class AndroidSigningPasswords
    {
        internal static void Set(bool alias, string value)
        {
#if UNITY_EDITOR_WIN
            string target = Target(alias);
            if (target != null) Write(target, value);
#endif
            SetSession(alias, value);
        }

        private static void SetSession(bool alias, string value)
        {
            if (alias) PlayerSettings.Android.keyaliasPass = value;
            else PlayerSettings.Android.keystorePass = value;
        }

#if UNITY_EDITOR_WIN
        private static string lastStore, lastAlias;

        [InitializeOnLoadMethod]
        private static void Initialize() => EditorApplication.delayCall += Restore;

        internal static void Restore()
        {
            Restore(false, ref lastStore);
            Restore(true, ref lastAlias);
        }

        private static void Restore(bool alias, ref string previousTarget)
        {
            string target = Target(alias);
            if (target == previousTarget) return;
            if (target == null && previousTarget != null) SetSession(alias, "");
            if (target != null)
            {
                string saved = Read(target);
                string session = alias ? PlayerSettings.Android.keyaliasPass : PlayerSettings.Android.keystorePass;
                if (saved != null) SetSession(alias, saved);
                else if (previousTarget != null) SetSession(alias, "");
                else if (!string.IsNullOrEmpty(session)) Write(target, session);
            }
            previousTarget = target;
        }

        private static string Target(bool alias)
        {
            string path = MobileReleaseChecks.SigningPath;
            string name = MobileReleaseChecks.KeyAlias;
            if (!PlayerSettings.Android.useCustomKeystore || string.IsNullOrEmpty(path) ||
                (alias && string.IsNullOrEmpty(name))) return null;
            return CredentialTarget(path, alias ? name : null);
        }

        private static string CredentialTarget(string path, string name)
        {
            string store = "Mote/AndroidSigning/" + Path.GetFullPath(path).ToUpperInvariant();
            return name == null ? store : store + "/alias/" + name;
        }

        internal static void MigrateLegacy(string source, string destination, string alias)
        {
            foreach (string name in new[] { null, alias })
            {
                string target = CredentialTarget(destination, name);
                if (Read(target) != null) continue;
                string previous = Read(CredentialTarget(source, name));
                if (previous != null) Write(target, previous);
            }
            lastStore = lastAlias = null;
            Restore();
        }

        private const int Generic = 1, LocalMachine = 2, NotFound = 1168;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Credential
        {
            public int Flags, Type;
            public string TargetName, Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public int BlobSize;
            public IntPtr Blob;
            public int Persist, AttributeCount;
            public IntPtr Attributes, TargetAlias, UserName;
        }

        [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

        [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredWrite(ref Credential credential, int flags);

        [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredDelete(string target, int type, int flags);

        [DllImport("advapi32.dll")]
        private static extern void CredFree(IntPtr credential);

        private static string Read(string target)
        {
            if (!CredRead(target, Generic, 0, out var pointer))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == NotFound) return null;
                throw new Win32Exception(error);
            }
            try
            {
                var data = Marshal.PtrToStructure<Credential>(pointer);
                return Marshal.PtrToStringUni(data.Blob, data.BlobSize / 2);
            }
            finally { CredFree(pointer); }
        }

        private static void Write(string target, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                if (!CredDelete(target, Generic, 0))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error != NotFound) throw new Win32Exception(error);
                }
                return;
            }
            var data = new Credential { Type = Generic, TargetName = target, Persist = LocalMachine,
                BlobSize = value.Length * 2, Blob = Marshal.StringToCoTaskMemUni(value) };
            try
            {
                if (!CredWrite(ref data, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally { Marshal.ZeroFreeCoTaskMemUnicode(data.Blob); }
        }
#else
        internal static void Restore() { }
#endif
    }
}
