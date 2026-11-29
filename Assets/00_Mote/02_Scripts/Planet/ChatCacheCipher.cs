using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DoHwa.Planet
{
    // Encrypt-then-MAC with independent per-room AES and HMAC keys.
    internal sealed class ChatCacheCipher
    {
        private readonly byte[] material;
        internal ChatCacheCipher(string key)
        {
            material = Convert.FromBase64String(key);
            if (material.Length != 64) throw new CryptographicException("Invalid cache key.");
        }

        private byte[] RoomKeys(string room)
        {
            using var derive = new HMACSHA512(material);
            return derive.ComputeHash(Encoding.UTF8.GetBytes("mote-chat-cache-v2/" + room));
        }

        internal byte[] Seal(string room, string json)
        {
            var keys = RoomKeys(room);
            using var aes = Aes.Create();
            aes.Key = new ArraySegment<byte>(keys, 0, 32).ToArray();
            aes.GenerateIV();
            using var enc = aes.CreateEncryptor();
            byte[] plain = Encoding.UTF8.GetBytes(json);
            var cipher = enc.TransformFinalBlock(plain, 0, plain.Length);
            byte[] packet = new byte[16 + cipher.Length + 32];
            Buffer.BlockCopy(aes.IV, 0, packet, 0, 16);
            Buffer.BlockCopy(cipher, 0, packet, 16, cipher.Length);
            using var mac = new HMACSHA256(new ArraySegment<byte>(keys, 32, 32).ToArray());
            var tag = mac.ComputeHash(packet, 0, packet.Length - 32);
            Buffer.BlockCopy(tag, 0, packet, packet.Length - 32, 32);
            return packet;
        }

        internal string Open(string room, byte[] packet)
        {
            if (packet.Length < 64 || packet.Length % 16 != 0) throw new InvalidDataException();
            var keys = RoomKeys(room);
            using var mac = new HMACSHA256(new ArraySegment<byte>(keys, 32, 32).ToArray());
            var tag = mac.ComputeHash(packet, 0, packet.Length - 32);
            if (!CryptographicOperations.FixedTimeEquals(tag, new ReadOnlySpan<byte>(packet, packet.Length - 32, 32)))
                throw new CryptographicException("Invalid cache signature.");
            using var aes = Aes.Create();
            aes.Key = new ArraySegment<byte>(keys, 0, 32).ToArray();
            aes.IV = new ArraySegment<byte>(packet, 0, 16).ToArray();
            using var dec = aes.CreateDecryptor();
            return Encoding.UTF8.GetString(dec.TransformFinalBlock(packet, 16, packet.Length - 48));
        }
    }
}
