using System.IO;
using System.Text.Json;

namespace AgentOrchestrator;

// Synced mode's records (SYNCED-BUILD.md): one per (Kind, Id), newest Changed wins (a tie: the larger Device, ordinal).
// Version is the primary's counter; a null Payload with Deleted = true is a tombstone.
internal sealed record SyncRecord(string Kind, string Id, long Version, DateTime Changed, string Device, bool Deleted, JsonElement? Payload);
// The device's POST /share/sync body: its outbox (a page: up to PageSize records or PageBytes) and the newest primary Version it has.
internal sealed record SyncRequest(int Protocol, string Device, long Since, List<SyncRecord> Changes);
// The primary's answer: its records with Version > Since in Version order, a page at a time; Version = the last one returned.
// Epoch names the primary's store: a new one means its Versions restarted (null from a primary on an older app).
internal sealed record SyncReply(int Protocol, string Primary, long Version, bool More, List<SyncRecord> Changes, string? Epoch = null);

// The record store, both sides: the primary answers Exchange; a device sends Request and takes the reply with Apply.
// Kept in <folder>\records.json. Not thread-safe: callers use it from one thread (the UI dispatcher).
internal sealed class SyncStore
{
    public const int Protocol = 1, PageSize = 500;
    public const string OlderApp = "This PC's app is older than "; // Exchange's 426: the primary's app speaks an older protocol
    public const int PageBytes = 4 << 20; // a page stops before the record that would take its serialized records past this
    internal static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private sealed record FileShape(int Schema, string? Primary, long Pulled, long Next, List<string>? Outbox, List<SyncRecord>? Records, string? Epoch, bool Forgot = false);

    private readonly string _path;
    private readonly Dictionary<(string Kind, string Id), SyncRecord> _records = [];
    private readonly HashSet<(string Kind, string Id)> _outbox = [];
    private long _next; // the last Version this store handed out

    private bool _unreadable; // Open could not read the file (locked, no access): Save leaves it alone

    private SyncStore(string path) => _path = path;

    public bool Damaged { get; private set; }
    public string PrimaryName { get; private set; } = "";
    public long Pulled { get; private set; }
    // The primary's store's name: minted by the primary's first Exchange on a store without one (new, damaged, or saved by an
    // older app); on a device, the epoch of the primary it last pulled from.
    public string Epoch { get; private set; } = "";
    // A first join's Forget has run (records.json): never again for this store, so edits made after a failed first sync are sent.
    public bool Forgot { get; private set; }
    public IReadOnlyCollection<SyncRecord> Records => _records.Values;
    public int Waiting => _outbox.Count;
    public bool Unsaved { get; private set; } // changed since the last Save

    // Missing file = empty store. A damaged one is renamed aside (kept) and the store starts empty with Damaged set.
    public static SyncStore Open(string folder)
    {
        var store = new SyncStore(Path.Combine(folder, "records.json"));
        if (!File.Exists(store._path))
            return store;
        FileShape? file = null;
        try
        {
            try { file = JsonSerializer.Deserialize<FileShape>(File.ReadAllText(store._path), Web); }
            catch (JsonException) { }
            if (file is null || file.Records?.Contains(null!) == true || file.Outbox?.Contains(null!) == true)
            {
                var aside = $"{store._path}.damaged-{DateTime.Now:yyyyMMddHHmmss}";
                for (var n = 1; File.Exists(aside); n++)
                    aside = $"{store._path}.damaged-{DateTime.Now:yyyyMMddHHmmss}-{n}";
                File.Move(store._path, aside);
                store.Damaged = true;
                return store;
            }
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            return new SyncStore(store._path) { Damaged = true, _unreadable = true }; // unreadable: empty in memory, the file stays as it is
        }
        store.PrimaryName = file.Primary ?? "";
        store.Pulled = file.Pulled;
        store.Epoch = file.Epoch ?? "";
        store.Forgot = file.Forgot;
        store._next = file.Next;
        foreach (var record in file.Records ?? [])
            store._records[(record.Kind, record.Id)] = record;
        foreach (var key in file.Outbox ?? [])
            if (key.Split('|', 2) is [var kind, var id])
                store._outbox.Add((kind, id));
        return store;
    }

    public SyncRecord? Get(string kind, string id) => _records.GetValueOrDefault((kind, id));

    // A local edit (null payload = delete). Stamped max(now, previous + 1 ms) so it beats what it replaces even when the
    // previous edit came from a PC whose clock runs ahead.
    public SyncRecord Put(string kind, string id, JsonElement? payload, string device, DateTime now)
    {
        var floor = Get(kind, id)?.Changed.AddMilliseconds(1) ?? DateTime.MinValue;
        now = now.ToUniversalTime();
        var record = new SyncRecord(kind, id, ++_next, now > floor ? now : floor, device, payload is null, payload);
        _records[(kind, id)] = record;
        _outbox.Add((kind, id));
        Unsaved = true;
        return record;
    }

    // Newest wins; true = theirs was taken.
    public bool Merge(SyncRecord theirs)
    {
        if (_records.TryGetValue((theirs.Kind, theirs.Id), out var mine) &&
            !(theirs.Changed != mine.Changed ? theirs.Changed > mine.Changed : string.CompareOrdinal(theirs.Device, mine.Device) > 0))
            return false;
        _records[(theirs.Kind, theirs.Id)] = theirs;
        Unsaved = true;
        return true;
    }

    // The primary's side: takes the device's changes (each taken one gets the next Version), answers a page of what it lacks.
    // taken: gets the records taken (to apply on the primary).
    public SyncReply Exchange(SyncRequest request, string primary, List<SyncRecord>? taken = null)
    {
        if (request.Protocol > Protocol)
            throw new ImageShare.HttpError(426, $"{OlderApp}{request.Device}'s: update it to sync");
        if (Epoch.Length == 0 || PrimaryName != primary) // a new store, or one that last pulled from another primary (this PC took over)
        {
            if (_unreadable)
                throw new ImageShare.HttpError(503, "The primary's sync store could not be read: restart the app on the primary");
            (Epoch, PrimaryName) = (Guid.NewGuid().ToString("N"), primary);
            _next = Math.Max(_next, _records.Count > 0 ? _records.Values.Max(r => r.Version) : 0);
            Unsaved = true;
        }
        foreach (var change in request.Changes)
            if (Merge(change))
            {
                var record = _records[(change.Kind, change.Id)] = change with { Version = ++_next };
                taken?.Add(record);
            }
        // ponytail: scans and sorts every record per page; keep a Version-ordered index if stores grow past tens of thousands.
        var (page, more) = Cut(_records.Values.Where(r => r.Version > request.Since).OrderBy(r => r.Version));
        return new(Protocol, primary, page.Count > 0 ? page[^1].Version : request.Since, more, page, Epoch);
    }

    // A page of records, in order: up to PageSize, stopping before one that would take the serialized total past PageBytes
    // (a page always holds at least one). More = records were left.
    private static (List<SyncRecord> Page, bool More) Cut(IEnumerable<SyncRecord> records)
    {
        var page = new List<SyncRecord>();
        long bytes = 0;
        foreach (var record in records)
        {
            var size = JsonSerializer.SerializeToUtf8Bytes(record, Web).Length;
            if (page.Count == PageSize || page.Count > 0 && bytes + size > PageBytes)
                return (page, true);
            page.Add(record);
            bytes += size;
        }
        return (page, false);
    }

    // Every record back into the outbox, tombstones too (a deletion must not be lost): for a primary that lost them (a new epoch).
    public void RequeueAll() => _outbox.UnionWith(_records.Keys);

    // A first join: this PC's records of these kinds go, outbox and all, so they are never sent and the primary's apply over them.
    public void Forget(IReadOnlySet<string> kinds)
    {
        var gone = _records.Keys.Where(k => kinds.Contains(k.Kind)).ToList();
        foreach (var key in gone)
            _records.Remove(key);
        Unsaved |= _outbox.RemoveWhere(k => kinds.Contains(k.Kind)) + gone.Count > 0 || !Forgot;
        Forgot = true;
    }

    // POST /share/sync's body checked before Exchange: why it is refused (400), or null. A newer protocol passes, for Exchange's 426.
    public static string? Invalid(SyncRequest? request, DateTime utcNow)
    {
        if (request is { Protocol: > Protocol })
            return null;
        if (request is not { Device.Length: > 0, Changes: not null })
            return "The body is not a sync request";
        foreach (var record in request.Changes)
        {
            if (record is not { Kind.Length: > 0, Id.Length: > 0, Device.Length: > 0 })
                return "A change has no kind, id or device";
            if (record.Changed > utcNow.AddDays(1))
                return $"A change is dated {record.Changed:u}, over a day ahead of this PC's clock";
        }
        return null;
    }

    // The device's side: a page of outbox records and the newest primary Version it has.
    public SyncRequest Request(string device) =>
        new(Protocol, device, Pulled, Cut(_outbox.Where(_records.ContainsKey).Select(key => _records[key])).Page);

    // Takes the primary's reply; a sent record leaves the outbox unless it was edited again while in flight. Answers the records taken.
    // The outbox goes first: a sent record that then loses to the reply's newer one must not stay in it.
    // A new epoch after another means the primary's store was rebuilt: pull from Version 0 and send every record again.
    public IReadOnlyList<SyncRecord> Apply(SyncReply reply, SyncRequest sent)
    {
        foreach (var record in sent.Changes)
            if (Get(record.Kind, record.Id)?.Changed == record.Changed && _outbox.Remove((record.Kind, record.Id)))
                Unsaved = true;
        var taken = reply.Changes.Where(Merge).ToList();
        Unsaved |= Pulled != reply.Version || PrimaryName != reply.Primary;
        Pulled = reply.Version;
        PrimaryName = reply.Primary;
        if (reply.Epoch is { } epoch && epoch != Epoch)
        {
            if (Epoch.Length > 0)
            {
                Pulled = 0;
                RequeueAll();
            }
            Epoch = epoch;
            Unsaved = true;
        }
        return taken;
    }

    // One sync, the device's side: Request, exchange (the wire), Apply, again while the primary has more, the outbox still
    // holds records this sync has not sent (a round that sends nothing new ends it, so it cannot spin), or the primary's epoch
    // changed (everything goes again). Answers the records
    // taken and the exchanges made. Throws what exchange throws; the rounds before it stay applied.
    // into: collects the records taken, also those of the rounds before a throw.
    public async Task<(List<SyncRecord> Taken, int Exchanges)> SyncAsync(string device, Func<SyncRequest, Task<SyncReply>> exchange, List<SyncRecord>? into = null)
    {
        var taken = into ?? new List<SyncRecord>();
        var sentBefore = new HashSet<(string, string, DateTime)>();
        for (var exchanges = 1; ; exchanges++)
        {
            var sent = Request(device);
            var fresh = sent.Changes.Count(r => sentBefore.Add((r.Kind, r.Id, r.Changed)));
            var reply = await exchange(sent);
            var epoch = Epoch;
            taken.AddRange(Apply(reply, sent));
            if (epoch.Length > 0 && epoch != Epoch)
            {
                sentBefore.Clear(); // the rebuilt primary needs them all again
                continue;
            }
            if (!reply.More && (fresh == 0 || Waiting == 0))
                return (taken, exchanges);
        }
    }

    // Atomic: a temp file, then moved over records.json.
    public void Save()
    {
        if (_unreadable) // never write an empty store over a file that could not be read (it may be whole)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var file = new FileShape(1, PrimaryName, Pulled, _next, _outbox.Select(key => $"{key.Kind}|{key.Id}").ToList(), _records.Values.ToList(), Epoch, Forgot);
        File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(file, Web));
        File.Move(_path + ".tmp", _path, overwrite: true);
        Unsaved = false;
    }

    public static void SelfTest()
    {
        static void Assert(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("SyncStore: " + what);
        }
        static JsonElement J(string json) => JsonSerializer.Deserialize<JsonElement>(json);
        static T Wire<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Web), Web)!;
        // One sync: the device's request and the primary's reply both cross the JSON wire format; repeats while More. Answers the exchanges made.
        static int Sync(SyncStore primary, SyncStore device, string name) =>
            device.SyncAsync(name, sent => Task.FromResult(Wire(primary.Exchange(Wire(sent), "P")))).GetAwaiter().GetResult().Exchanges;
        static string? Value(SyncStore store, string id) => store.Get("setting", id)?.Payload?.GetString();

        var root = Path.Combine(Path.GetTempPath(), "ao-sync-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var P = Open(Path.Combine(root, "P"));
            var A = Open(Path.Combine(root, "A"));
            var B = Open(Path.Combine(root, "B"));
            bool All(string id, string value) => Value(P, id) == value && Value(A, id) == value && Value(B, id) == value;
            void Both() { Sync(P, A, "A"); Sync(P, B, "B"); Sync(P, A, "A"); }
            var t0 = new DateTime(2026, 12, 4, 8, 0, 0, DateTimeKind.Utc);

            A.Put("setting", "Theme", J("\"Gold\""), "A", t0);
            Sync(P, A, "A");
            Sync(P, B, "B");
            Assert(Value(B, "Theme") == "Gold" && A.Waiting == 0, "(a) a setting put on A reaches B, and A's outbox empties");

            A.Put("setting", "Theme", J("\"Blue\""), "A", t0.AddMinutes(1));
            B.Put("setting", "Emoji", J("\"On\""), "B", t0.AddMinutes(1));
            Both();
            Assert(All("Theme", "Blue") && All("Emoji", "On"), "(b) offline edits to different records both arrive everywhere");

            var t1 = t0.AddMinutes(2);
            A.Put("setting", "Theme", J("\"Red\""), "A", t1);
            B.Put("setting", "Theme", J("\"Green\""), "B", t1.AddSeconds(5));
            Both();
            Assert(All("Theme", "Green"), "(c) the newer edit wins");
            A.Put("setting", "Tie", J("\"a\""), "A", t1);
            B.Put("setting", "Tie", J("\"b\""), "B", t1);
            Both();
            Assert(All("Tie", "b"), "(c) on an exact tie the larger device name wins");

            A.Put("setting", "Emoji", null, "A", t0.AddMinutes(3));
            Sync(P, A, "A");
            Sync(P, B, "B");
            Assert(B.Get("setting", "Emoji") is { Deleted: true, Payload: null }, "(d) a delete reaches B as a tombstone");

            A.Put("setting", "Font", J("\"Serif\""), "A", t0.AddMinutes(4));
            A.Save();
            A = Open(Path.Combine(root, "A"));
            Assert(A.Waiting == 1 && Value(A, "Font") == "Serif" && A.PrimaryName == "P" && !A.Damaged, "(e) the outbox and records survive a restart");
            Sync(P, A, "A");
            Sync(P, B, "B");
            Assert(Value(B, "Font") == "Serif" && A.Waiting == 0, "(e) the saved offline change is delivered after the restart");

            A.Put("setting", "Font", J("\"Sans\""), "A", t0.AddMinutes(5));
            var inFlight = A.Request("A");
            A.Put("setting", "Font", J("\"Mono\""), "A", t0.AddMinutes(6));
            A.Apply(P.Exchange(inFlight, "P"), inFlight);
            Assert(A.Waiting == 1 && Value(P, "Font") == "Sans" && Value(A, "Font") == "Mono", "(f) a record edited while in flight stays in the outbox");
            A.Save(); // so the Unsaved check below measures this sync alone
            Sync(P, A, "A");
            Assert(Value(P, "Font") == "Mono" && A.Waiting == 0, "(f) the next sync sends the newer value");
            Assert(A.Unsaved, "a sync that cleared the outbox leaves the store to save");
            A.Save();
            Sync(P, A, "A");
            Assert(!A.Unsaved, "a sync that changed nothing leaves nothing to save");
            B.Save();
            Sync(P, B, "B");
            Assert(B.Unsaved && Value(B, "Font") == "Mono", "a sync that took records leaves the store to save");

            var P2 = Open(Path.Combine(root, "P2"));
            for (var i = 0; i < 1200; i++)
                P2.Put("note", $"n{i}", J(i.ToString()), "P", t0);
            var C = Open(Path.Combine(root, "C"));
            Assert(Sync(P2, C, "C") == 3 && C.Records.Count == 1200 && C.Pulled == 1200 && C.Get("note", "n1199")?.Payload?.GetInt32() == 1199,
                "(g) 1,200 records arrive in three pages");

            var hurt = Path.Combine(root, "H");
            Directory.CreateDirectory(hurt);
            File.WriteAllText(Path.Combine(hurt, "records.json"), "{not json");
            var H = Open(hurt);
            var aside = Directory.GetFiles(hurt, "records.json.damaged-*");
            Assert(H.Damaged && H.Records.Count == 0 && aside.Length == 1 && File.ReadAllText(aside[0]) == "{not json", "(h) a damaged file is set aside and kept");

            var refused = (Status: 0, Message: "");
            try { P.Exchange(new(2, "A", 0, []), "P"); }
            catch (ImageShare.HttpError x) { refused = (x.Status, x.Message); }
            Assert(refused == (426, "This PC's app is older than A's: update it to sync"), "(i) a newer protocol is refused with 426");

            var now = t0.AddDays(1);
            A.Put("setting", "Theme", J("\"Skewed\""), "A", now.AddHours(1));
            Sync(P, A, "A");
            Sync(P, B, "B");
            var fixedTheme = B.Put("setting", "Theme", J("\"Fixed\""), "B", now);
            Assert(fixedTheme.Changed == A.Get("setting", "Theme")!.Changed.AddMilliseconds(1), "(j) an edit after a clock-ahead one is stamped 1 ms after it");
            Sync(P, B, "B");
            Sync(P, A, "A");
            Assert(All("Theme", "Fixed"), "(j) the later edit wins despite the other PC's clock running ahead");

            A.Put("setting", "Lost", J("\"a\""), "A", now.AddHours(2));
            B.Put("setting", "Lost", J("\"b\""), "B", now.AddHours(3));
            Sync(P, B, "B");
            var lost = A.Request("A");
            A.Apply(P.Exchange(lost, "P"), lost);
            Assert(Value(A, "Lost") == "b" && A.Waiting == 0, "(k) a record that lost a conflict leaves the outbox in the same exchange");

            var P3 = Open(Path.Combine(root, "P3"));
            for (var i = 0; i < 1000; i++)
                P3.Put("note", $"n{i}", J(i.ToString()), "P", t0);
            Assert(Sync(P3, Open(Path.Combine(root, "D")), "D") == 2, "(l) exactly 1,000 records take exactly two exchanges");

            var P4 = Open(Path.Combine(root, "P4"));
            var E = Open(Path.Combine(root, "E"));
            for (var i = 0; i < 1200; i++)
                E.Put("note", $"n{i}", J(i.ToString()), "E", t0);
            Assert(Sync(P4, E, "E") == 3 && E.Waiting == 0 && P4.Records.Count == 1200, "(m) an outbox over a page is all sent in one sync");

            var ghost = Path.Combine(root, "G");
            Directory.CreateDirectory(ghost);
            File.WriteAllText(Path.Combine(ghost, "records.json"), "{\"schema\":1,\"outbox\":[\"setting|Ghost\"],\"records\":[]}");
            var G = Open(ghost);
            Assert(G.Waiting == 1 && Sync(Open(Path.Combine(root, "P5")), G, "G") == 1, "(m) an outbox key it cannot send does not keep the sync going");

            var nulls = Path.Combine(root, "N");
            Directory.CreateDirectory(nulls);
            File.WriteAllText(Path.Combine(nulls, "records.json"), "{\"schema\":1,\"records\":[null]}");
            var stamp = DateTime.Now;
            foreach (var taken in new[] { stamp, stamp.AddSeconds(1) })
                File.WriteAllText(Path.Combine(nulls, $"records.json.damaged-{taken:yyyyMMddHHmmss}"), "older");
            var N = Open(nulls);
            Assert(N.Damaged && N.Records.Count == 0 && Directory.GetFiles(nulls, "records.json.damaged-*").Length == 3,
                "(h) a null record is damage, and the set-aside name never overwrites an older one");

            var nullBox = Path.Combine(root, "NB");
            Directory.CreateDirectory(nullBox);
            File.WriteAllText(Path.Combine(nullBox, "records.json"), "{\"schema\":1,\"outbox\":[null],\"records\":[]}");
            var NB = Open(nullBox);
            Assert(NB.Damaged && NB.Records.Count == 0 && Directory.GetFiles(nullBox, "records.json.damaged-*").Length == 1 && !File.Exists(Path.Combine(nullBox, "records.json")),
                "(h) a null outbox entry is damage: set aside");

            var lockedDir = Path.Combine(root, "L");
            Directory.CreateDirectory(lockedDir);
            var lockedFile = Path.Combine(lockedDir, "records.json");
            File.WriteAllText(lockedFile, "whole");
            SyncStore L;
            using (new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None))
                L = Open(lockedDir);
            L.Put("setting", "Theme", J("\"Gold\""), "A", t0);
            L.Save();
            Assert(L.Damaged && File.ReadAllText(lockedFile) == "whole", "(h) a store that could not be read never writes over its file");

            var later = DateTime.UtcNow;
            SyncRecord Rec(string? kind = "setting", string? id = "Theme", string? device = "A", DateTime? changed = null) =>
                new(kind!, id!, 0, changed ?? later, device!, false, null);
            SyncRequest Ask(params SyncRecord?[] changes) => new(Protocol, "A", 0, changes.ToList()!);
            Assert(Invalid(Ask(Rec()), later) is null && Invalid(Ask(Rec(changed: later.AddHours(23))), later) is null && Invalid(new(Protocol, "A", 0, []), later) is null,
                "(n) a well-formed request is valid");
            Assert(Invalid(null, later) is not null && Invalid(new(Protocol, "A", 0, null!), later) is not null && Invalid(new(Protocol, "", 0, []), later) is not null &&
                Invalid(Ask((SyncRecord?)null), later) is not null && Invalid(Ask(Rec(kind: null)), later) is not null && Invalid(Ask(Rec(kind: "")), later) is not null &&
                Invalid(Ask(Rec(id: null)), later) is not null && Invalid(Ask(Rec(id: "")), later) is not null && Invalid(Ask(Rec(device: null)), later) is not null &&
                Invalid(Ask(Rec(device: "")), later) is not null && Invalid(Ask(Rec(changed: later.AddDays(1).AddMinutes(1))), later) is not null,
                "(n) a malformed request or record, or one dated over a day ahead, is refused");
            Assert(Invalid(new(Protocol + 1, "A", 0, null!), later) is null, "(n) a newer protocol is left to Exchange's 426");

            Sync(P, A, "A");
            Assert(P.Epoch.Length == 32 && A.Epoch == P.Epoch, "(o) the primary mints an epoch and the device takes it");
            P.Save();
            Assert(Open(Path.Combine(root, "P")).Epoch == P.Epoch, "(o) the epoch survives a restart");
            var old = Open(ghost); // saved by an older app: no "epoch"
            Assert(old.Epoch == "" && old.Exchange(new(Protocol, "G", 0, []), "P") is { Epoch.Length: 32 } && old.Unsaved && old.Epoch.Length == 32,
                "(o) a store saved without an epoch opens with none, and its first Exchange mints one to save");
            var live = A.Records.Select(r => r.Id).ToHashSet(); // tombstones too: a deletion survives the rebuild
            P = Open(Path.Combine(root, "P-rebuilt"));
            var (up, down) = (new HashSet<string>(), new HashSet<string>());
            A.SyncAsync("A", sent =>
            {
                up.UnionWith(sent.Changes.Select(r => r.Id));
                var reply = Wire(P.Exchange(Wire(sent), "P"));
                down.UnionWith(reply.Changes.Select(r => r.Id));
                return Task.FromResult(reply);
            }).GetAwaiter().GetResult();
            Assert(up.SetEquals(live) && down.SetEquals(live) && P.Records.Select(r => r.Id).ToHashSet().SetEquals(live) &&
                A.Pulled == P.Records.Max(r => r.Version) && A.Epoch == P.Epoch && A.Waiting == 0,
                "(o) after the primary is rebuilt, the device's next sync sends and receives every record");

            var big = J("\"" + new string('x', 3 << 20) + "\"");
            var (P7, Q, R) = (Open(Path.Combine(root, "P7")), Open(Path.Combine(root, "Q")), Open(Path.Combine(root, "R")));
            for (var i = 0; i < 3; i++)
                Q.Put("skill", $"s{i}", big, "Q", t0);
            var oneRecord = JsonSerializer.SerializeToUtf8Bytes(Q.Get("skill", "s0"), Web).Length;
            var bodies = new List<int>();
            var upload = Q.SyncAsync("Q", sent =>
            {
                bodies.Add(JsonSerializer.SerializeToUtf8Bytes(sent, Web).Length);
                return Task.FromResult(Wire(P7.Exchange(Wire(sent), "P")));
            }).GetAwaiter().GetResult().Exchanges;
            Assert(upload == 3 && Q.Waiting == 0 && P7.Records.Count == 3 && bodies.All(b => b <= PageBytes + oneRecord),
                "(p) three 3 MB records go up in three exchanges, each body at most a page and one record");
            Assert(Sync(P7, R, "R") == 3 && R.Records.Count == 3 && R.Pulled == 3, "(p) three 3 MB records come down in three exchanges");

            A.Save();
            var (epochBefore, pulledBefore, waitingBefore) = (A.Epoch, A.Pulled, A.Waiting);
            var none = A.Request("A");
            A.Apply(JsonSerializer.Deserialize<SyncReply>($"{{\"protocol\":1,\"primary\":\"P\",\"version\":{A.Pulled},\"more\":false,\"changes\":[]}}", Web)!, none);
            Assert(A.Epoch == epochBefore && A.Pulled == pulledBefore && A.Waiting == waitingBefore && !A.Unsaved, "(q) a reply with no epoch changes nothing");

            // (r) A PC that becomes the primary (its store last pulled from another primary) answers under a new epoch, numbering
            // above every Version it holds, so devices that pulled from the old primary start over.
            var oldEpoch = A.Epoch;
            var top = A.Records.Max(r => r.Version);
            var asPrimary = A.Exchange(new(Protocol, "B", 0, [new("setting", "NewOne", 0, t0.AddHours(9), "B", false, J("1"))]), "A");
            Assert(asPrimary.Epoch != oldEpoch && asPrimary.Epoch is { Length: > 0 } && A.Get("setting", "NewOne")!.Version > top,
                "(r) a PC that becomes the primary answers under a new epoch, numbering above what it holds");
            // (s) a tombstone is requeued too: after a primary rebuild a deletion is not lost
            var T = Open(Path.Combine(root, "T"));
            T.Put("setting", "Gone", null, "T", t0);
            T.Save();
            T = Open(Path.Combine(root, "T"));
            var TP = Open(Path.Combine(root, "TP"));
            Sync(TP, T, "T");
            T.RequeueAll();
            Assert(T.Waiting == 1, "(s) RequeueAll puts tombstones back in the outbox too");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
