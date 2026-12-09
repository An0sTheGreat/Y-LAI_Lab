using System.Security.Cryptography;

namespace AgentOrchestrator;

// The file access password (Settings > Connections, MainWindow.FileAccess.cs): its PBKDF2 hash lives device-only in settings.json;
// POST /api/files/unlock trades the password for a token the web app keeps in memory and sends as ?ft= on every file route.
// Tokens live 8 hours and all die on Reset (the password set, changed or removed). After 5 wrong passwords in a row, unlock is
// refused for 1 minute, doubling with each lockout; a right password resets the run of wrong ones, never the doubling.
internal sealed class FileAccessLock
{
    private static readonly TimeSpan Life = TimeSpan.FromHours(8);
    private const int TriesPerLockout = 5;
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTime> _tokens = []; // token -> when it expires
    private int _lockouts; // lockouts so far: the next one lasts 2^_lockouts minutes
    private DateTime _lockedUntil;

    // Wrong passwords in a row (the PC's log line).
    public int Wrong { get; private set; }

    public static (string Hash, string Salt) HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return (Convert.ToBase64String(Derive(password, salt)), Convert.ToBase64String(salt));
    }

    public static bool Verify(string password, string hash, string salt)
    {
        try { return CryptographicOperations.FixedTimeEquals(Derive(password, Convert.FromBase64String(salt)), Convert.FromBase64String(hash)); }
        catch (FormatException) { return false; }
    }

    private static byte[] Derive(string password, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(password, salt, 210_000, HashAlgorithmName.SHA256, 32);

    // A new token, or null: a wrong password (retryAfter zero) or a lockout, the password not even tried (retryAfter > 0).
    public string? Unlock(string password, string? hash, string? salt, DateTime now, out TimeSpan retryAfter)
    {
        lock (_gate)
        {
            retryAfter = _lockedUntil > now ? _lockedUntil - now : TimeSpan.Zero;
            if (retryAfter > TimeSpan.Zero)
                return null;
            if (hash is null || salt is null || !Verify(password, hash, salt))
            {
                if (++Wrong % TriesPerLockout == 0)
                    _lockedUntil = now + TimeSpan.FromMinutes(1 << Math.Min(_lockouts++, 20));
                return null;
            }
            Wrong = 0;
            var token = ModelShare.NewKey(); // 32 random bytes, base64url
            _tokens[token] = now + Life;
            return token;
        }
    }

    public bool Check(string? token, DateTime now)
    {
        lock (_gate)
        {
            if (token is null || !_tokens.TryGetValue(token, out var expires))
                return false;
            if (now < expires)
                return true;
            _tokens.Remove(token);
            return false;
        }
    }

    public void Reset()
    {
        lock (_gate)
            _tokens.Clear();
    }

    public static void SelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("self-test failed: FileAccessLock: " + what);
        }
        static bool About(TimeSpan t, double seconds) => Math.Abs(t.TotalSeconds - seconds) < 2;
        var (hash, salt) = HashPassword("right one");
        Check(Convert.FromBase64String(hash).Length == 32 && Convert.FromBase64String(salt).Length == 16, "a 32-byte hash and a 16-byte salt");
        Check(Verify("right one", hash, salt) && !Verify("wrong one", hash, salt) && !Verify("right one", hash, "not base64!"), "Verify");

        var lk = new FileAccessLock();
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 5; i++)
            Check(lk.Unlock("nope", hash, salt, now, out var wait) is null && wait == TimeSpan.Zero, $"wrong try {i + 1} is refused as wrong, not locked");
        Check(lk.Wrong == 5, "five wrong in a row are counted");
        Check(lk.Unlock("right one", hash, salt, now, out var locked) is null && About(locked, 60), $"the 6th try, right, is locked out for about 60 s ({locked})");
        now += TimeSpan.FromSeconds(61);
        var token = lk.Unlock("right one", hash, salt, now, out _);
        Check(token is { Length: 43 } && lk.Wrong == 0, "61 s later the right password unlocks and resets the count");
        for (var i = 0; i < 5; i++)
            lk.Unlock("nope", hash, salt, now, out _);
        Check(lk.Unlock("right one", hash, salt, now, out var longer) is null && About(longer, 120), $"the next lockout is about 120 s ({longer})");

        Check(lk.Check(token, now) && lk.Check(token, now + TimeSpan.FromHours(8) - TimeSpan.FromSeconds(1)), "a token checks true within 8 hours");
        Check(!lk.Check(token, now + TimeSpan.FromHours(8) + TimeSpan.FromSeconds(1)), "a token checks false 8 h 1 s after its unlock");
        Check(!lk.Check(null, now) && !lk.Check("made-up", now), "no token or an unknown one checks false");

        var fresh = new FileAccessLock();
        var kept = fresh.Unlock("right one", hash, salt, now, out _);
        Check(fresh.Check(kept, now), "a fresh token checks true");
        fresh.Reset();
        Check(!fresh.Check(kept, now), "after Reset an earlier token checks false");
    }
}
