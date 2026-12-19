using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace QDM.Platform.Unix
{
    /// <summary>
    /// Last-resort password store when the system keyring is not available (a Linux desktop without
    /// Secret Service): AES-GCM with a random key in a file only this user can read (chmod 600).
    /// Weaker than a keyring, never clear text in settings.json.
    /// </summary>
    sealed class KeyFileSecrets : ISecretStore
    {
        const string Prefix = "qdmkey:";
        readonly string _keyFile;
        public KeyFileSecrets(string dataDir) { _keyFile = Path.Combine(dataDir, ".secret-key"); }

        byte[] Key()
        {
            if (File.Exists(_keyFile)) { var k = File.ReadAllBytes(_keyFile); if (k.Length == 32) return k; }
            Directory.CreateDirectory(Path.GetDirectoryName(_keyFile));
            var key = RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(_keyFile, key);
            try { File.SetUnixFileMode(_keyFile, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            return key;
        }

        public bool Owns(string stored) => stored != null && stored.StartsWith(Prefix);

        public string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return plain;
            try
            {
                var nonce = RandomNumberGenerator.GetBytes(12);
                var data = Encoding.UTF8.GetBytes(plain);
                var cipher = new byte[data.Length]; var tag = new byte[16];
                using var aes = new AesGcm(Key(), 16);
                aes.Encrypt(nonce, data, cipher, tag);
                var all = new byte[12 + 16 + cipher.Length];
                nonce.CopyTo(all, 0); tag.CopyTo(all, 12); cipher.CopyTo(all, 28);
                return Prefix + Convert.ToBase64String(all);
            }
            catch { return null; }
        }

        public string Unprotect(string stored)
        {
            if (!Owns(stored)) return stored;
            try
            {
                var all = Convert.FromBase64String(stored.Substring(Prefix.Length));
                var plain = new byte[all.Length - 28];
                using var aes = new AesGcm(Key(), 16);
                aes.Decrypt(all.AsSpan(0, 12), all.AsSpan(28), all.AsSpan(12, 16), plain);
                return Encoding.UTF8.GetString(plain);
            }
            catch { return ""; }
        }
    }

    /// <summary>clamscan when installed (exit 1 = virus found). Windows Defender has no counterpart here.</summary>
    sealed class ClamAv : IAntivirus
    {
        public int ThreatExitCode => 1;
        public string DefaultScanner() => Proc.Which("clamscan");
        public string DefaultArgs(string file) => $"--no-summary \"{file}\"";
    }

    /// <summary>The Windows installer cannot update a Linux / macOS copy: QDM opens the release page instead.</summary>
    sealed class ManualUpdates : IUpdateInstaller
    {
        public bool CanSelfInstall => false;
        public string FileName(string version) => $"QDM-{version}";
        public bool VerifySignature(string file) => true;
        public void Launch(string file) { }
    }
}
