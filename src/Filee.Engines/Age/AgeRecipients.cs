// age v1 recipient and identity types (#2089): scrypt passphrases, X25519 and the post-quantum
// hybrid MLKEM768-X25519 (X-Wing) HPKE type. All cryptographic primitives come from BouncyCastle.

using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Kems;
using Org.BouncyCastle.Crypto.Parameters;

namespace Filee.Engines.Age;

internal abstract class AgeIdentity
{
    /// <summary>Tries every stanza in the header; returns false when no stanza matched this identity.</summary>
    public abstract bool TryUnwrap(IReadOnlyList<AgeStanza> stanzas, out byte[] fileKey, out AgeFailure failure);

    protected static bool CheckBody(AgeStanza stanza, int size, out AgeFailure failure)
    {
        if (stanza.Body.Length != size)
        {
            failure = AgeFailure.NoMatch;
            return false;
        }
        failure = AgeFailure.Ok;
        return true;
    }
}

internal static class AgeScrypt
{
    public const int DefaultWorkFactor = 18;
    public const int MaxWorkFactor = 20;
    private const string Label = "age-encryption.org/v1/scrypt";
    private const int SaltSize = 16;
    private static readonly byte[] ZeroNonce = new byte[12];

    public static AgeStanza Wrap(ReadOnlySpan<byte> fileKey, string passphrase, int logN = DefaultWorkFactor)
    {
        if (passphrase.Length == 0)
            throw new ArgumentException("The passphrase can't be empty.", nameof(passphrase));
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var derived = SCrypt.Generate(Encoding.UTF8.GetBytes(passphrase), [.. Encoding.ASCII.GetBytes(Label), .. salt],
            1 << logN, 8, 1, 32);
        var body = AgePrimitives.Seal(derived, ZeroNonce, fileKey);
        CryptographicOperations.ZeroMemory(derived);
        return new AgeStanza("scrypt", [AgePrimitives.Base64(salt), logN.ToString()], body);
    }

    public static bool TryUnwrap(AgeStanza stanza, string passphrase, out byte[] fileKey, out AgeFailure failure)
    {
        fileKey = [];
        failure = AgeFailure.HeaderFailure;
        if (stanza.Type != "scrypt" || stanza.Args.Count != 2
            || !AgePrimitives.TryBase64(stanza.Args[0], out var salt) || salt.Length != SaltSize
            || !IsDecimal(stanza.Args[1]))
            return false;
        if (!int.TryParse(stanza.Args[1], out var logN))
            return false;
        if (logN < 1 || logN > MaxWorkFactor)
            return false;
        if (stanza.Body.Length != 16 + 16)
            return false;
        // Cap scrypt's memory at 1 GiB (N=2^20, r=8, p=1) before allocating anything.
        var derived = SCrypt.Generate(Encoding.UTF8.GetBytes(passphrase), [.. Encoding.ASCII.GetBytes(Label), .. salt],
            1 << logN, 8, 1, 32);
        var opened = AgePrimitives.TryOpen(derived, ZeroNonce, stanza.Body, out fileKey);
        CryptographicOperations.ZeroMemory(derived);
        failure = opened ? AgeFailure.Ok : AgeFailure.NoMatch;
        return opened;
    }

    private static bool IsDecimal(string text)
    {
        if (text.Length == 0 || text[0] is < '1' or > '9')
            return false;
        return text.All(c => c is >= '0' and <= '9');
    }
}

internal sealed class AgeScryptIdentity(string passphrase) : AgeIdentity
{
    public override bool TryUnwrap(IReadOnlyList<AgeStanza> stanzas, out byte[] fileKey, out AgeFailure failure)
    {
        fileKey = [];
        failure = AgeFailure.NoMatch;
        // An scrypt stanza must be the only stanza in the header (age v1 spec).
        if (stanzas.Any(s => s.Type == "scrypt") && stanzas.Count != 1)
        {
            failure = AgeFailure.HeaderFailure;
            return false;
        }
        foreach (var stanza in stanzas)
        {
            if (stanza.Type == "scrypt")
                return AgeScrypt.TryUnwrap(stanza, passphrase, out fileKey, out failure);
        }
        return false;
    }
}

internal sealed class AgeX25519Identity(byte[] secret) : AgeIdentity
{
    private const string SecretHrp = "AGE-SECRET-KEY-";
    private const string RecipientHrp = "age";
    private const string Label = "age-encryption.org/v1/X25519";
    private static readonly byte[] ZeroNonce = new byte[12];

    public byte[] PublicKey => new X25519PrivateKeyParameters(secret).GeneratePublicKey().GetEncoded();

    public static AgeX25519Identity Generate()
    {
        var secret = new byte[32];
        RandomNumberGenerator.Fill(secret);
        return new AgeX25519Identity(secret);
    }

    public static bool TryParseSecret(string text, out AgeX25519Identity? identity)
    {
        identity = null;
        if (!AgePrimitives.TryBech32Decode(text, out var hrp, out var bytes)
            || !string.Equals(hrp, SecretHrp, StringComparison.OrdinalIgnoreCase) || bytes.Length != 32)
            return false;
        identity = new AgeX25519Identity(bytes);
        return true;
    }

    public static bool TryParseRecipient(string text, out byte[] publicKey)
    {
        publicKey = [];
        return AgePrimitives.TryBech32Decode(text, out var hrp, out var bytes)
            && hrp == RecipientHrp && bytes.Length == 32 && (bytes[31] & 0x80) == 0
            && Assign(bytes, out publicKey);
    }

    private static bool Assign(byte[] bytes, out byte[] target)
    {
        target = bytes;
        return true;
    }

    public string SecretKey => AgePrimitives.Bech32Encode(SecretHrp, secret).ToUpperInvariant();
    public string RecipientKey => AgePrimitives.Bech32Encode(RecipientHrp, PublicKey);

    public AgeStanza Wrap(ReadOnlySpan<byte> fileKey, ReadOnlySpan<byte> recipient)
    {
        var ephemeral = new X25519PrivateKeyParameters(RandomNumberGenerator.GetBytes(32));
        var share = ephemeral.GeneratePublicKey().GetEncoded();
        var shared = new byte[32];
        ephemeral.GenerateSecret(new X25519PublicKeyParameters(recipient.ToArray()), shared);
        if (CryptographicOperations.FixedTimeEquals(shared, new byte[32]))
            throw new CryptographicException("Low-order X25519 public key.");
        var key = AgePrimitives.HkdfSha256(shared, [.. share, .. recipient], Label, 32);
        var body = AgePrimitives.Seal(key, ZeroNonce, fileKey);
        CryptographicOperations.ZeroMemory(shared);
        CryptographicOperations.ZeroMemory(key);
        return new AgeStanza("X25519", [AgePrimitives.Base64(share)], body);
    }

    public override bool TryUnwrap(IReadOnlyList<AgeStanza> stanzas, out byte[] fileKey, out AgeFailure failure)
    {
        fileKey = [];
        failure = AgeFailure.NoMatch;
        foreach (var stanza in stanzas)
        {
            if (stanza.Type != "X25519")
                continue;
            if (stanza.Args.Count != 1 || !AgePrimitives.TryBase64(stanza.Args[0], out var share)
                || share.Length != 32 || stanza.Body.Length != 32)
            {
                failure = AgeFailure.HeaderFailure;
                return false;
            }
            var secretKey = new X25519PrivateKeyParameters(secret);
            var shared = new byte[32];
            try
            {
                secretKey.GenerateSecret(new X25519PublicKeyParameters(share), shared);
            }
            catch (InvalidOperationException)
            {
                failure = AgeFailure.HeaderFailure;
                return false;
            }
            if (CryptographicOperations.FixedTimeEquals(shared, new byte[32]))
            {
                failure = AgeFailure.HeaderFailure;
                return false;
            }
            var key = AgePrimitives.HkdfSha256(shared, [.. share, .. PublicKey], Label, 32);
            var opened = AgePrimitives.TryOpen(key, ZeroNonce, stanza.Body, out fileKey);
            CryptographicOperations.ZeroMemory(shared);
            CryptographicOperations.ZeroMemory(key);
            if (opened)
                return true;
        }
        return false;
    }
}

/// <summary>
/// age's post-quantum MLKEM768-X25519 (X-Wing) hybrid recipient: HPKE Base with the X-Wing KEM, HKDF-SHA-256 and
/// ChaCha20-Poly1305, as in draft-ietf-hpke-pq / filippo.io/hpke-pq.
/// </summary>
internal sealed class AgeHybridIdentity(byte[] secret) : AgeIdentity
{
    private const string SecretHrp = "AGE-SECRET-KEY-PQ-";
    private const string RecipientHrp = "age1pq";
    private const string Info = "age-encryption.org/mlkem768x25519";
    private const int CtMlKemSize = 1088;
    private const int EncSize = 1120;
    private const int BodySize = 16 + 16;
    private const ushort KemId = 0x647a;
    private const ushort KdfId = 0x0001;
    private const ushort AeadId = 0x0001;
    private static readonly byte[] XWingLabel = [0x5c, 0x2e, 0x2f, 0x2f, 0x5e, 0x5c];

    private readonly byte[] _seed = secret;
    private byte[]? _publicKey;

    public byte[] PublicKey => _publicKey ??= DerivePublicKey(_seed);

    public static AgeHybridIdentity Generate()
    {
        var secret = new byte[32];
        RandomNumberGenerator.Fill(secret);
        return new AgeHybridIdentity(secret);
    }

    public static bool TryParseSecret(string text, out AgeHybridIdentity? identity)
    {
        identity = null;
        return AgePrimitives.TryBech32Decode(text, out var hrp, out var bytes)
            && string.Equals(hrp, SecretHrp, StringComparison.OrdinalIgnoreCase) && bytes.Length == 32
            && Assign(bytes, out identity);
    }

    public static bool TryParseRecipient(string text, out byte[] publicKey)
    {
        publicKey = [];
        return AgePrimitives.TryBech32Decode(text, out var hrp, out var bytes)
            && hrp == RecipientHrp && bytes.Length == 1216 && Assign(bytes, out publicKey);
    }

    private static bool Assign(byte[] bytes, out AgeHybridIdentity? identity)
    {
        identity = new AgeHybridIdentity(bytes);
        return true;
    }

    private static bool Assign(byte[] bytes, out byte[] target)
    {
        target = bytes;
        return true;
    }

    public string SecretKey => AgePrimitives.Bech32Encode(SecretHrp, _seed).ToUpperInvariant();
    public string RecipientKey => AgePrimitives.Bech32Encode(RecipientHrp, PublicKey);

    internal static (byte[] MlKemSeed, byte[] XSecret, byte[] MlKemPublic, byte[] XPublic) Expand(byte[] seed)
    {
        var shake = new ShakeDigest(256);
        shake.BlockUpdate(seed);
        var expanded = new byte[96];
        shake.OutputFinal(expanded, 0, 96);
        var mlkemPrivate = MLKemPrivateKeyParameters.FromSeed(MLKemParameters.ml_kem_768, expanded[..64]);
        var xSecret = expanded[64..96];
        var xPublic = new X25519PrivateKeyParameters(xSecret).GeneratePublicKey().GetEncoded();
        return (expanded[..64], xSecret, mlkemPrivate.GetPublicKeyEncoded(), xPublic);
    }

    private static byte[] DerivePublicKey(byte[] seed)
    {
        var (_, _, mlkemPublic, xPublic) = Expand(seed);
        return [.. mlkemPublic, .. xPublic];
    }

    internal static byte[] Combine(ReadOnlySpan<byte> ssMlKem, ReadOnlySpan<byte> ssX, ReadOnlySpan<byte> ctX, ReadOnlySpan<byte> pkX)
    {
        var sha3 = new Sha3Digest(256);
        foreach (var part in new[] { ssMlKem.ToArray(), ssX.ToArray(), ctX.ToArray(), pkX.ToArray(), XWingLabel })
            sha3.BlockUpdate(part, 0, part.Length);
        var combined = new byte[32];
        sha3.DoFinal(combined, 0);
        return combined;
    }

    private static byte[] SuiteId()
    {
        var suite = new byte[10];
        Encoding.ASCII.GetBytes("HPKE", suite);
        suite[4] = (byte)(KemId >> 8); suite[5] = (byte)(KemId & 0xff);
        suite[6] = (byte)(KdfId >> 8); suite[7] = (byte)(KdfId & 0xff);
        suite[8] = (byte)(AeadId >> 8); suite[9] = (byte)(AeadId & 0xff);
        return suite;
    }

    private static byte[] LabeledExtract(ReadOnlySpan<byte> suite, string label, ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt)
    {
        byte[] labeled = [.. Encoding.ASCII.GetBytes("HPKE-v1"), .. suite, .. Encoding.ASCII.GetBytes(label), .. ikm];
        return AgePrimitives.HkdfExtract(labeled, salt);
    }

    private static byte[] LabeledExpand(ReadOnlySpan<byte> suite, string label, ReadOnlySpan<byte> prk, ReadOnlySpan<byte> info, int length)
    {
        byte[] labeled = [.. BitConverter.GetBytes((ushort)length).Reverse().ToArray(), .. Encoding.ASCII.GetBytes("HPKE-v1"),
            .. suite, .. Encoding.ASCII.GetBytes(label), .. info];
        return AgePrimitives.HkdfExpand(prk, labeled, length);
    }

    internal static (byte[] Key, byte[] Nonce) HpkeContext(ReadOnlySpan<byte> sharedSecret)
    {
        var suite = SuiteId();
        var pskIdHash = LabeledExtract(suite, "psk_id_hash", [], []);
        var infoHash = LabeledExtract(suite, "info_hash", Encoding.ASCII.GetBytes(Info), []);
        byte[] ksContext = [0, .. pskIdHash, .. infoHash];
        var secret = LabeledExtract(suite, "secret", [], sharedSecret);
        var key = LabeledExpand(suite, "key", secret, ksContext, 32);
        var nonce = LabeledExpand(suite, "base_nonce", secret, ksContext, 12);
        return (key, nonce);
    }

    public static AgeStanza Wrap(ReadOnlySpan<byte> fileKey, ReadOnlySpan<byte> recipient)
    {
        if (recipient.Length != 1216)
            throw new ArgumentException("Invalid hybrid recipient key.", nameof(recipient));
        var pkM = recipient[..1184];
        var pkX = recipient[1184..];
        var encapsulator = new MLKemEncapsulator(MLKemParameters.ml_kem_768);
        encapsulator.Init(MLKemPublicKeyParameters.FromEncoding(MLKemParameters.ml_kem_768, pkM.ToArray()));
        var ctM = new byte[encapsulator.EncapsulationLength];
        var ssM = new byte[encapsulator.SecretLength];
        encapsulator.Encapsulate(ctM, ssM);
        var ephemeral = new X25519PrivateKeyParameters(RandomNumberGenerator.GetBytes(32));
        var ctX = ephemeral.GeneratePublicKey().GetEncoded();
        var ssX = new byte[32];
        ephemeral.GenerateSecret(new X25519PublicKeyParameters(pkX), ssX);
        if (CryptographicOperations.FixedTimeEquals(ssX, new byte[32]))
            throw new CryptographicException("Low-order X25519 public key.");
        var shared = Combine(ssM, ssX, ctX, pkX);
        var (key, nonce) = HpkeContext(shared);
        var body = AgePrimitives.Seal(key, nonce, fileKey);
        CryptographicOperations.ZeroMemory(ssM);
        CryptographicOperations.ZeroMemory(ssX);
        CryptographicOperations.ZeroMemory(shared);
        CryptographicOperations.ZeroMemory(key);
        return new AgeStanza("mlkem768x25519", [AgePrimitives.Base64([.. ctM, .. ctX])], body);
    }

    public override bool TryUnwrap(IReadOnlyList<AgeStanza> stanzas, out byte[] fileKey, out AgeFailure failure)
    {
        fileKey = [];
        failure = AgeFailure.NoMatch;
        foreach (var stanza in stanzas)
        {
            if (stanza.Type != "mlkem768x25519")
                continue;
            if (stanza.Args.Count != 1 || !AgePrimitives.TryBase64(stanza.Args[0], out var enc)
                || enc.Length != EncSize || stanza.Body.Length != BodySize)
            {
                failure = AgeFailure.HeaderFailure;
                return false;
            }
            var (mlkemSeed, xSecret, mlkemPublic, xPublic) = Expand(_seed);
            var decapsulator = new MLKemDecapsulator(MLKemParameters.ml_kem_768);
            decapsulator.Init(MLKemPrivateKeyParameters.FromSeed(MLKemParameters.ml_kem_768, mlkemSeed));
            var ssM = new byte[32];
            decapsulator.Decapsulate(enc[..CtMlKemSize], ssM);
            var ctX = enc[CtMlKemSize..];
            var ssX = new byte[32];
            try
            {
                new X25519PrivateKeyParameters(xSecret).GenerateSecret(new X25519PublicKeyParameters(ctX), ssX);
            }
            catch (InvalidOperationException)
            {
                failure = AgeFailure.HeaderFailure;
                return false;
            }
            if (CryptographicOperations.FixedTimeEquals(ssX, new byte[32]))
            {
                failure = AgeFailure.HeaderFailure;
                return false;
            }
            var shared = Combine(ssM, ssX, ctX, xPublic);
            var (key, nonce) = HpkeContext(shared);
            var opened = AgePrimitives.TryOpen(key, nonce, stanza.Body, out fileKey);
            CryptographicOperations.ZeroMemory(ssM);
            CryptographicOperations.ZeroMemory(ssX);
            CryptographicOperations.ZeroMemory(shared);
            CryptographicOperations.ZeroMemory(key);
            if (opened)
                return true;
        }
        return false;
    }
}
