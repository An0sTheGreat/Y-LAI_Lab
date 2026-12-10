using System.Security.Cryptography;

namespace AgentOrchestrator;

// The web app lock (MainWindow.FileAccess.cs): a password and/or a PIN of 4-8 digits, each a PBKDF2 hash device-only in
// settings.json. POST /api/unlock trades either for a token the web app keeps in memory and sends as ?ft= on every route
// (WebLockGate, while the lock is on). A token lives 8 hours from its last use; all die on Reset (a secret set, changed or
// removed, or the lock switched). After 5 wrong secrets in a row (password and PIN share the count), unlock is refused for
// 1 minute, doubling with each lockout; a right one resets the run of wrong ones, never the doubling.
internal sealed class FileAccessLock
{
    private static readonly TimeSpan Life = TimeSpan.FromHours(8);
    private const int TriesPerLockout = 5;
    private readonly object _gate = new(); // tokens, counts, generation: never held across PBKDF2, so Check never waits on it
    private readonly object _verify = new(); // one Unlock at a time, so the wrong count stays exact under parallel tries
    private readonly Dictionary<string, DateTime> _tokens = []; // token -> when it expires
    private int _lockouts; // lockouts so far: the next one lasts 2^_lockouts minutes
    private DateTime _lockedUntil;
    private int _generation; // bumped by Reset: an Unlock that began before it mints nothing

    // Wrong secrets in a row.
    public int Wrong { get; private set; }

    public static (string Hash, string Salt) HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return (Convert.ToBase64String(Derive(password, salt)), Convert.ToBase64String(salt));
    }

    // A PIN is 4-8 ASCII digits (^[0-9]{4,8}$); anything else: null, refused.
    public static (string Hash, string Salt)? HashPin(string pin) =>
        pin.Length is >= 4 and <= 8 && pin.All(char.IsAsciiDigit) ? HashPassword(pin) : null;

    public static bool Verify(string password, string hash, string salt)
    {
        try { return CryptographicOperations.FixedTimeEquals(Derive(password, Convert.FromBase64String(salt)), Convert.FromBase64String(hash)); }
        catch (FormatException) { return false; }
    }

    private static byte[] Derive(string password, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(password, salt, 210_000, HashAlgorithmName.SHA256, 32);

    // A new token, or null: a wrong secret (retryAfter zero), a lockout, the secret not even tried (retryAfter > 0), or a Reset
    // while it was being checked (not counted). secrets: the set ones' (hash, salt), read after the generation is taken.
    // wrong: the wrong ones in a row after this try.
    public string? Unlock(string secret, Func<IEnumerable<(string? Hash, string? Salt)>> secrets, DateTime now, out TimeSpan retryAfter, out int wrong)
    {
        lock (_verify)
        {
            int generation;
            lock (_gate)
            {
                wrong = Wrong;
                retryAfter = _lockedUntil > now ? _lockedUntil - now : TimeSpan.Zero;
                if (retryAfter > TimeSpan.Zero)
                    return null;
                generation = _generation;
            }
            var right = secrets().Any(s => s.Hash is not null && s.Salt is not null && Verify(secret, s.Hash, s.Salt));
            lock (_gate)
            {
                if (generation != _generation)
                    return null;
                if (!right)
                {
                    if (++Wrong % TriesPerLockout == 0)
                        _lockedUntil = now + TimeSpan.FromMinutes(1 << Math.Min(_lockouts++, 20));
                    wrong = Wrong;
                    return null;
                }
                Wrong = wrong = 0;
                var token = ModelShare.NewKey(); // 32 random bytes, base64url
                _tokens[token] = now + Life;
                return token;
            }
        }
    }

    // True for a live token, and its 8 hours start again.
    public bool Check(string? token, DateTime now)
    {
        lock (_gate)
        {
            if (token is null || !_tokens.TryGetValue(token, out var expires))
                return false;
            if (now < expires)
            {
                _tokens[token] = now + Life;
                return true;
            }
            _tokens.Remove(token);
            return false;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _tokens.Clear();
            _generation++;
        }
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
        Check(HashPin("123") is null && HashPin("12345a") is null && HashPin("123456789") is null && HashPin("1234\n") is null && HashPin("１２３４") is null,
            "a PIN that is not 4-8 ASCII digits is refused");
        Check(HashPin("12345678") is not null, "an 8-digit PIN is taken");
        var (pinHash, pinSalt) = HashPin("2468") ?? throw new InvalidOperationException("self-test failed: FileAccessLock: a 4-digit PIN is refused");
        IEnumerable<(string?, string?)> Both() => [(hash, salt), (pinHash, pinSalt)];

        var lk = new FileAccessLock();
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 5; i++)
            Check(lk.Unlock("nope", Both, now, out var wait, out var count) is null && wait == TimeSpan.Zero && count == i + 1, $"wrong try {i + 1} is refused as wrong, not locked, and counted");
        Check(lk.Wrong == 5, "five wrong in a row are counted");
        Check(lk.Unlock("right one", Both, now, out var locked, out _) is null && About(locked, 60), $"the 6th try, right, is locked out for about 60 s ({locked})");
        now += TimeSpan.FromSeconds(61);
        var token = lk.Unlock("right one", Both, now, out _, out var reset);
        Check(token is { Length: 43 } && lk.Wrong == 0 && reset == 0, "61 s later the right password unlocks and resets the count");
        Check(lk.Unlock("2468", Both, now, out _, out _) is { Length: 43 } pinToken && pinToken != token, "the PIN unlocks too");
        for (var i = 0; i < 3; i++)
            lk.Unlock("1357", Both, now, out _, out _);
        for (var i = 0; i < 2; i++)
            lk.Unlock("nope", Both, now, out _, out _);
        Check(lk.Unlock("2468", Both, now, out var longer, out _) is null && About(longer, 120), $"3 wrong PINs and 2 wrong passwords make one lockout, about 120 s ({longer})");

        Check(!lk.Check(null, now) && !lk.Check("made-up", now), "no token or an unknown one checks false");
        Check(lk.Check(token, now + TimeSpan.FromHours(7) + TimeSpan.FromMinutes(59)) && lk.Check(token, now + TimeSpan.FromHours(15)),
            "a token used at +7h59m still checks true at +15h (8 hours from its last use)");
        var idle = new FileAccessLock();
        var never = idle.Unlock("right one", Both, now, out _, out _);
        Check(!idle.Check(never, now + TimeSpan.FromHours(8)), "a token never used is dead at +8h");

        var fresh = new FileAccessLock();
        var kept = fresh.Unlock("right one", Both, now, out _, out _);
        Check(fresh.Check(kept, now), "a fresh token checks true");
        fresh.Reset();
        Check(!fresh.Check(kept, now), "after Reset an earlier token checks false");
        Check(fresh.Unlock("right one", () => { fresh.Reset(); return Both(); }, now, out _, out var racing) is null && racing == 0 && fresh.Wrong == 0,
            "an unlock racing a change (Reset while it checks) gets no token and is not counted");
        Check(fresh.Unlock("right one", Both, now, out _, out _) is { Length: 43 }, "the next unlock after the change gets one");
    }
}
