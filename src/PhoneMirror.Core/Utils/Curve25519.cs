using System;
using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace AirPlay.Utils
{
    /// <summary>
    /// Drop-in replacement for the org.whispersystems.curve25519 library
    /// (incompatible with net8.0), implemented on top of BouncyCastle X25519.
    /// </summary>
    public sealed class Curve25519
    {
        public const string BEST = "BEST";

        public static Curve25519 getInstance(string type) => new Curve25519();

        public Curve25519KeyPair generateKeyPair()
        {
            var seed = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(seed);
            }
            return FromSeed(seed);
        }

        public Curve25519KeyPair FromSeed(byte[] seed)
        {
            var priv = new X25519PrivateKeyParameters(seed, 0);
            return new Curve25519KeyPair(priv.GeneratePublicKey().GetEncoded(), priv.GetEncoded());
        }

        public byte[] calculateAgreement(byte[] privateKey, byte[] publicKey)
        {
            var privParams = new X25519PrivateKeyParameters(privateKey, 0);
            var pubParams = new X25519PublicKeyParameters(publicKey, 0);
            var agreement = new X25519Agreement();
            agreement.Init(privParams);
            var shared = new byte[32];
            agreement.CalculateAgreement(pubParams, shared, 0);
            return shared;
        }
    }

    public sealed class Curve25519KeyPair
    {
        private readonly byte[] _publicKey;
        private readonly byte[] _privateKey;

        public Curve25519KeyPair(byte[] publicKey, byte[] privateKey)
        {
            _publicKey = publicKey;
            _privateKey = privateKey;
        }

        public byte[] getPublicKey() => _publicKey;
        public byte[] getPrivateKey() => _privateKey;
    }
}
