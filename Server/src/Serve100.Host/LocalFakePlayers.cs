using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// One configurable synthetic town actor. Fake players have no account, assets or save row;
/// they only produce native 110CN town projections (N2 Mode0 + N23, N22 movement and N12 chat).
/// IDs are reserved in 60000..60999 so they can never collide with ordinary character IDs.
/// </summary>
public sealed record FakePlayerDefinition
{
    public ushort Id { get; init; }
    public string Name { get; init; } = "";
    public byte Job { get; init; } = 0;
    public byte Level { get; init; } = 110;
    public byte GrowType { get; init; } = 0x33;
    public int ChannelId { get; init; } = LocalChannelCatalog.TownId;
    public ushort Town { get; init; } = 38;
    public ushort Area { get; init; } = 0;
    public ushort X { get; init; } = 520;
    public ushort Y { get; init; } = 230;
    public byte Direction { get; init; } = 5;
    public bool Enabled { get; init; } = true;
    public bool MoveEnabled { get; init; } = true;
    public ushort MoveRadius { get; init; } = 120;
    public ushort MoveSpeed { get; init; } = 100;
    public int MoveIntervalMs { get; init; } = 400;
    public bool ChatEnabled { get; init; } = true;
    public string[] ChatMessages { get; init; } = [];
    public int ChatIntervalMs { get; init; } = 15000;
    /// <summary>穿戴装备模板 ID（武器/防具/首饰/特殊装备）；空表示使用按职业的默认完整装备模板。</summary>
    public uint[] EquipmentTemplateIds { get; init; } = [];
    /// <summary>穿戴装扮模板 ID（avatar）；空表示不穿戴额外装扮，使用职业默认外观。</summary>
    public uint[] AvatarTemplateIds { get; init; } = [];
    /// <summary>行为类型：Stand=固定站街，Stroll=按路点巡街，Disassembler=开启分解机的站街假人。</summary>
    public string Kind { get; init; } = "Stand";
    /// <summary>Stroll 路点；为空且 MoveEnabled 时保留旧版随机走动。</summary>
    public FakeWaypoint[] Waypoints { get; init; } = [];
    /// <summary>巡街移动速度（像素/秒）。</summary>
    public ushort PixelsPerSecond { get; init; } = 120;
    /// <summary>N546 动作通知里的动画速度参数。</summary>
    public ushort Speed { get; init; } = 100;
    public byte MachineLevel { get; init; } = 1;
    public uint Fee { get; init; } = 0;
}

public sealed record FakeWaypoint(ushort X, ushort Y, int WaitMilliseconds = 0, byte GridDirection = 0);

/// <summary>
/// Owns the in-memory runtime state of configured fake town actors and reconciles them to real
/// online connections. It never creates GameSession, accounts, assets or database rows. Real
/// player state is read from the existing LocalPlayerConnections directory and all outbound
/// frames use each connection's authenticated projection queue.
/// </summary>
public sealed partial class LocalFakePlayerService : BackgroundService
{
    public const ushort FirstId = 60000;
    public const ushort LastId = 60999;
    public const int MaximumPlayers = 64;
    public const int MaximumMessages = 32;
    private static readonly byte[] ActorStats = LocalEntryPackets.Stats(new LocalStatsView(
        HpMax: 1000, MpMax: 800, Strength: 50, Vitality: 40, Intelligence: 35, Spirit: 30,
        FireResistance: 0, WaterResistance: 0, DarkResistance: 0, LightResistance: 0,
        InventoryLimit: 50000, HpRegenSpeed: 10, MpRegenSpeed: 10, MoveSpeed: 100,
        AttackSpeed: 100, CastSpeed: 100, HitRecovery: 500, JumpPower: 100, Weight: 1000));
    private static readonly JsonSerializerOptions FileJson = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private sealed class RuntimeFake
    {
        public required FakePlayerDefinition Definition { get; init; }
        public required int Version { get; init; }
        public ushort CurrentX { get; set; }
        public ushort CurrentY { get; set; }
        public ushort TargetX { get; set; }
        public ushort TargetY { get; set; }
        public bool HasTarget { get; set; }
        public byte LastGrid { get; set; } = 5;
        public long NextMoveAtMs { get; set; }
        public long NextChatAtMs { get; set; }
        public int ChatIndex { get; set; }
        public int ChatVersion { get; set; }
        public string? LastMessage { get; set; }
        // Stroll waypoint runtime state (linear interpolation between waypoints, wait at each stop).
        public int WaypointIndex { get; set; }
        public bool Moving { get; set; }
        public bool Waiting { get; set; }
        public long WaitUntilMs { get; set; }
        public long SegmentStartMs { get; set; }
        public long SegmentEndMs { get; set; }
        public ushort SegmentFromX { get; set; }
        public ushort SegmentFromY { get; set; }
        public ushort SegmentToX { get; set; }
        public ushort SegmentToY { get; set; }
        public byte SegmentGrid { get; set; } = 5;
        public bool ShopOpen { get; set; }
        public ushort Durability { get; set; }
        public Guid ShopId { get; set; }
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public string LastKind { get; set; } = "Stand";
    }

    private sealed record SeenState(int Version, ushort X, ushort Y, int ChatVersion, bool ShopOpen = false);

    private sealed record PersistedFile(int SchemaVersion, FakePlayerDefinition[] Players, bool Enabled = true);

    private readonly string _root;
    private readonly string _path;
    private readonly LocalPlayerConnections _players;
    private readonly ILocalTownRoutes? _towns;
    private readonly ILocalItemTemplates? _items;
    private readonly LocalCommerceCatalog? _commerce;
    private readonly ILocalCharacterTemplates? _templates;
    private readonly ILocalExpertJobCatalog? _expertJobs;
    private readonly ILogger<LocalFakePlayerService>? _log;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _tickGate = new(1, 1);
    private readonly Dictionary<ushort, RuntimeFake> _fakes = [];
    private readonly Dictionary<Guid, Dictionary<ushort, SeenState>> _seen = [];
    private readonly Dictionary<Guid, string> _seenScene = [];
    private readonly Random _random = new();
    private int _version;
    private bool _loaded;
    private bool _globalEnabled = true;

    public LocalFakePlayerService(string root, LocalPlayerConnections players, ILocalTownRoutes? towns = null,
        ILogger<LocalFakePlayerService>? log = null, Func<DateTimeOffset>? clock = null,
        ILocalItemTemplates? items = null, LocalCommerceCatalog? commerce = null, ILocalCharacterTemplates? templates = null,
        ILocalExpertJobCatalog? expertJobs = null)
    {
        _root = Path.GetFullPath(root);
        _path = Path.Combine(_root, "runtime", "fake-players.json");
        _players = players;
        _towns = towns;
        _items = items;
        _commerce = commerce;
        _templates = templates;
        _expertJobs = expertJobs;
        _log = log;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public string ConfigPath => _path;

    public bool GlobalEnabled
    {
        get
        {
            lock (_gate)
            {
                EnsureLoaded();
                return _globalEnabled;
            }
        }
    }

    public uint ChannelLoad(ushort channel)
    {
        lock (_gate)
        {
            EnsureLoaded();
            if (!_globalEnabled) return 0;
            return (uint)_fakes.Values.Count(row => row.Definition.Enabled && row.Definition.ChannelId == channel);
        }
    }

    public FakePlayerDefinition[] List()
    {
        lock (_gate)
        {
            EnsureLoaded();
            return _fakes.Values.OrderBy(row => row.Definition.Id).Select(row => row.Definition).ToArray();
        }
    }

    public LocalGmAdminReply GetReply()
    {
        try
        {
            lock (_gate)
            {
                EnsureLoaded();
                return new("Ok")
                {
                    FakePlayers = _fakes.Values.OrderBy(row => row.Definition.Id).Select(row => row.Definition).ToArray(),
                    FakePlayersEnabled = _globalEnabled
                };
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ProtocolException)
        { return new("Rejected", error.Message); }
    }

    public LocalGmAdminReply SetReply(FakePlayerDefinition? definition)
    {
        if (definition is null) return new("Rejected", "缺少假人配置");
        try
        {
            var saved = Set(definition);
            return new("Ok") { FakePlayers = List(), FakePlayersEnabled = GlobalEnabled };
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or ProtocolException)
        { return new("Rejected", error.Message); }
    }

    public LocalGmAdminReply SetGlobalEnabledReply(bool? enabled)
    {
        if (enabled is null) return new("Rejected", "缺少假人全局开关状态");
        try
        {
            bool value = enabled.Value;
            bool changed;
            lock (_gate)
            {
                EnsureLoaded();
                bool previous = _globalEnabled;
                changed = previous != value;
                if (changed)
                {
                    _globalEnabled = value;
                    // 全局关闭后旧分解报价立即失效；重新开启时需重新进入分解机。
                    var rotated = !value ? _fakes.Values.Where(row => row.Definition.Kind == "Disassembler").Select(row => (Fake: row, Old: row.ShopId)).ToArray() : [];
                    if (!value)
                        foreach (var row in rotated) row.Fake.ShopId = Guid.NewGuid();
                    try { Save(); }
                    catch
                    {
                        _globalEnabled = previous;
                        foreach (var row in rotated) row.Fake.ShopId = row.Old;
                        throw;
                    }
                }
            }
            if (changed) _log?.LogInformation("FakePlayerGlobalToggled Enabled={Enabled}", value);
            return new("Ok") { FakePlayers = List(), FakePlayersEnabled = value };
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ProtocolException)
        { return new("Rejected", error.Message); }
    }

    public FakePlayerDefinition Set(FakePlayerDefinition input)
    {
        if (input is null) throw new InvalidDataException("缺少假人配置");
        lock (_gate)
        {
            EnsureLoaded();
            var normalized = Normalize(input, out ushort id);
            if (!_fakes.ContainsKey(id) && _fakes.Count >= MaximumPlayers)
                throw new InvalidDataException($"最多只能配置 {MaximumPlayers} 个假人");
            if (id == 0)
            {
                for (ushort candidate = FirstId; candidate <= LastId; candidate++)
                {
                    if (_fakes.ContainsKey(candidate)) continue;
                    if (_players.CurrentPlayers().Any(view => view.Identity.Uid == candidate)) continue;
                    id = candidate;
                    break;
                }
                if (id == 0) throw new InvalidDataException("假人编号已用完（60000–60999）");
            }
            normalized = normalized with { Id = id };
            Validate(normalized);
            if (_fakes.Values.Any(row => row.Definition.Id != id && string.Equals(row.Definition.Name, normalized.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("已存在同名假人：" + normalized.Name);
            if (_players.CurrentPlayers().Any(view => view.Identity.Uid == normalized.Id))
                throw new InvalidDataException("假人编号与当前在线真实角色冲突：" + normalized.Id);
            long nowMs = _clock().ToUnixTimeMilliseconds();
            _fakes[id] = CreateRuntime(normalized, nowMs);
            Save();
            _log?.LogInformation("FakePlayerSaved {Id} {Name} {Channel} {Town}/{Area} {X},{Y} Enabled={Enabled}",
                id, normalized.Name, normalized.ChannelId, normalized.Town, normalized.Area, normalized.X, normalized.Y, normalized.Enabled);
            return normalized;
        }
    }

    public LocalGmAdminReply DeleteReply(ushort id)
    {
        try
        {
            bool removed = Delete(id);
            return removed ? new("Ok") { FakePlayers = List(), FakePlayersEnabled = GlobalEnabled } : new("Rejected", "假人不存在：" + id);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ProtocolException)
        { return new("Rejected", error.Message); }
    }

    public bool Delete(ushort id)
    {
        lock (_gate)
        {
            EnsureLoaded();
            if (!_fakes.Remove(id)) return false;
            Save();
            _log?.LogInformation("FakePlayerDeleted {Id}", id);
            return true;
        }
    }

    public async Task<LocalGmAdminReply> SayReplyAsync(ushort id, string? text, CancellationToken token)
    {
        string message = (text ?? "").Trim();
        if (message.Length == 0) return new("Rejected", "请输入假人要说的话");
        try
        {
            if (!GlobalEnabled) return new("Rejected", "在线假人全局开关已关闭，无法发言");
            await _tickGate.WaitAsync(token);
            try
            {
                await TickCoreAsync(token);
                RuntimeFake? fake;
                lock (_gate) _fakes.TryGetValue(id, out fake);
                if (fake is null || !fake.Definition.Enabled) return new("Rejected", "假人不存在或未启用：" + id);
                int sent = await DeliverChatAsync(fake.Definition.Id, message, token);
                _log?.LogInformation("FakePlayerSaid {Id} {Name} Recipients={Sent}", id, fake.Definition.Name, sent);
                return new("Ok") { SentCount = sent, FakePlayers = List(), FakePlayersEnabled = GlobalEnabled };
            }
            finally { _tickGate.Release(); }
        }
        catch (ProtocolException error) { return new("Rejected", error.Message); }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidDataException)
        { return new("Rejected", error.Message); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(100, stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await TickAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { _log?.LogWarning(error, "FakePlayerTickFailed"); }
            try { await Task.Delay(100, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task TickAsync(CancellationToken token = default)
    {
        await _tickGate.WaitAsync(token);
        try { await TickCoreAsync(token); }
        finally { _tickGate.Release(); }
    }

    private async Task TickCoreAsync(CancellationToken token)
    {
        long nowMs = _clock().ToUnixTimeMilliseconds();
        List<RuntimeFake> fakes;
        lock (_gate)
        {
            EnsureLoaded();
            if (_globalEnabled)
            {
                foreach (var fake in _fakes.Values) Advance(fake, nowMs);
                fakes = _fakes.Values.OrderBy(row => row.Definition.Id).ToList();
            }
            else
            {
                // 全局关闭时保留配置和内存状态，但停止移动/聊天，并让下方对账逻辑向已投影玩家发送 N526/N6。
                fakes = [];
            }
        }
        var viewers = _players.CurrentPlayers().Where(IsEligibleViewer).ToArray();
        var occupied = _players.CurrentPlayers().Where(view => view.Identity.Uid != 0).Select(view => view.Identity.Uid).ToHashSet();
        var active = viewers.Select(view => view.Identity.Session.Id).ToHashSet();
        foreach (var session in _seen.Keys.Where(key => !active.Contains(key)).ToArray())
        {
            _seen.Remove(session);
            _seenScene.Remove(session);
        }
        foreach (var viewer in viewers)
        {
            token.ThrowIfCancellationRequested();
            var session = viewer.Identity.Session.Id;
            if (!_seen.TryGetValue(session, out var seen))
            {
                seen = [];
                _seen[session] = seen;
            }
            var selected = viewer.Account.Selected!;
            ushort town = selected.Town, area = selected.Area;
            if (viewer.Snapshot.Get<LocalTownLivePosition>() is { } live && live.Matches(viewer.Account, selected))
            {
                town = live.Town; area = live.Area;
            }
            string sceneKey = $"{viewer.Identity.ChannelId}:{town}:{area}";
            if (!_seenScene.TryGetValue(session, out var priorScene) || priorScene != sceneKey)
            {
                // 客户端在切换城镇/区域/频道时会清空场景 actor 表；新区域从头对账。
                seen.Clear();
                _seenScene[session] = sceneKey;
            }
            var visible = fakes.Where(fake => fake.Definition.Enabled && Matches(viewer, fake.Definition, occupied, town, area)).ToArray();
            // 不再可见：先 N526 关店（如果之前开着），再 N6 移除投影。
            foreach (ushort id in seen.Keys.ToArray())
            {
                var fake = visible.FirstOrDefault(row => row.Definition.Id == id);
                bool keep = fake is not null && seen[id].Version == fake.Version;
                if (keep) continue;
                var previous = seen[id];
                bool removed = true;
                if (previous.ShopOpen)
                {
                    byte[] close = Frame(LocalExpertJobShopPackets.ClosedOpcode, LocalExpertJobShopPackets.Closed(id));
                    if (await TrySendAsync(viewer, close, () => _players.IsCurrent(viewer.Identity), token)) removed = true; else removed = false;
                }
                if (removed)
                {
                    byte[] remove = Frame(6, LocalSocialPresencePackets.Remove(id));
                    if (await TrySendAsync(viewer, remove, () => _players.IsCurrent(viewer.Identity), token))
                        seen.Remove(id);
                }
            }
            // 新可见 actor：先发 N2 Mode0，再发一次覆盖本 tick 全部可见集合的 N24 TownSnapshot，最后补 N525 分解机开店。
            var entering = visible.Where(fake => !seen.ContainsKey(fake.Definition.Id)).ToArray();
            var enteredIds = entering.Select(fake => fake.Definition.Id).ToHashSet();
            if (entering.Length > 0)
            {
                var views = visible.Select(fake => BuildView(fake.Definition, (byte)viewer.Identity.ChannelId, fake.CurrentX, fake.CurrentY, town, area)).ToArray();
                byte[] snapshot = Frame(LocalEntryPackets.TownOpcode, Client110SocialPackets.TownSnapshot(town, area, views));
                bool ok = true;
                foreach (var fake in entering)
                {
                    byte[] mode0 = Frame(LocalEntryPackets.RosterOpcode, Client110EntryPackets.Mode0(BuildView(fake.Definition, (byte)viewer.Identity.ChannelId, fake.CurrentX, fake.CurrentY, town, area)));
                    if (!await TrySendAsync(viewer, mode0, () => _players.IsCurrent(viewer.Identity), token)) { ok = false; break; }
                }
                if (ok && !await TrySendAsync(viewer, snapshot, () => _players.IsCurrent(viewer.Identity), token)) ok = false;
                if (ok)
                {
                    foreach (var fake in entering)
                    {
                        var def = fake.Definition;
                        if (def.Kind == "Disassembler" && fake.ShopOpen)
                        {
                            byte[] open = Frame(LocalExpertJobShopPackets.OpenedOpcode, LocalExpertJobShopPackets.Opened(0, def.Id,
                                Math.Max((byte)1, def.MachineLevel), def.Town, def.Area, fake.CurrentX, fake.CurrentY, checked((int)def.Fee), LocalExpertJobShopPackets.DeployedState, []));
                            await TrySendAsync(viewer, open, () => _players.IsCurrent(viewer.Identity), token);
                        }
                        seen[def.Id] = new(fake.Version, fake.CurrentX, fake.CurrentY, fake.ChatVersion, fake.ShopOpen);
                    }
                }
            }
            // 已可见 actor 的状态变化：N546 动作/坐标，N525/N526 分解机开关，N12 聊天。
            foreach (var fake in visible)
            {
                if (!seen.TryGetValue(fake.Definition.Id, out var state)) continue;
                var def = fake.Definition;
                // 入场 tick 已用 N24 带出当前位置，本 tick 不再重复发 N546。
                if (!enteredIds.Contains(def.Id) && (state.X != fake.CurrentX || state.Y != fake.CurrentY || fake.Moving))
                {
                    byte[] motion = Frame(Client110SocialPackets.MotionNoticeOpcode, Client110SocialPackets.MotionNotice(
                        def.Id, fake.CurrentX, fake.CurrentY, fake.LastGrid, (ushort)Math.Clamp((int)def.Speed, 1, 1000)));
                    if (await TrySendAsync(viewer, motion, () => _players.IsCurrent(viewer.Identity), token))
                        seen[def.Id] = state with { X = fake.CurrentX, Y = fake.CurrentY };
                }
                if (state.ShopOpen != fake.ShopOpen && def.Kind == "Disassembler")
                {
                    byte[] shop = fake.ShopOpen
                        ? Frame(LocalExpertJobShopPackets.OpenedOpcode, LocalExpertJobShopPackets.Opened(0, def.Id, Math.Max((byte)1, def.MachineLevel), def.Town, def.Area, fake.CurrentX, fake.CurrentY, checked((int)def.Fee), LocalExpertJobShopPackets.DeployedState, []))
                        : Frame(LocalExpertJobShopPackets.ClosedOpcode, LocalExpertJobShopPackets.Closed(def.Id));
                    if (await TrySendAsync(viewer, shop, () => _players.IsCurrent(viewer.Identity), token))
                        seen[def.Id] = seen[def.Id] with { ShopOpen = fake.ShopOpen };
                }
                if (fake.ChatVersion > state.ChatVersion && fake.LastMessage is { } message)
                {
                    byte[] chat = Frame(Client110SocialPackets.ChatNoticeOpcode,
                        Client110SocialPackets.ChatNotice(3, def.Id, message));
                    if (await TrySendAsync(viewer, chat, () => _players.IsCurrent(viewer.Identity), token))
                        seen[def.Id] = state with { ChatVersion = fake.ChatVersion };
                }
            }
        }
    }

    private async Task<int> DeliverChatAsync(ushort id, string message, CancellationToken token)
    {
        byte[] frame = Frame(Client110SocialPackets.ChatNoticeOpcode, Client110SocialPackets.ChatNotice(3, id, message));
        int sent = 0;
        foreach (var viewer in _players.CurrentPlayers().Where(IsEligibleViewer))
        {
            if (!_seen.TryGetValue(viewer.Identity.Session.Id, out var seen) || !seen.ContainsKey(id)) continue;
            if (await TrySendAsync(viewer, frame, () => _players.IsCurrent(viewer.Identity), token)) sent++;
        }
        return sent;
    }

    private List<byte[]> EntryFrames(LocalPlayerConnectionView viewer, FakePlayerDefinition definition, RuntimeFake fake)
    {
        var view = BuildView(definition, (byte)viewer.Identity.ChannelId, fake.CurrentX, fake.CurrentY);
        // 与真实玩家城镇入场一致：N2 Mode0 已携带完整穿戴摘要（含装备/装扮模板、强化与颜色），随后 N23 标记同场景。
        return
        [
            Frame(LocalEntryPackets.RosterOpcode, Client110EntryPackets.Mode0(view)),
            Frame(LocalEntryPackets.AreaOpcode, Client110EntryPackets.Area(view))
        ];
    }

    private LocalCharacterView BuildView(FakePlayerDefinition definition, byte channel, ushort x, ushort y, ushort? liveTown = null, ushort? liveArea = null)
    {
        var worn = BuildWorn(definition);
        var weapon = worn.FirstOrDefault(row => row.Slot == 12);
        LocalWeaponView? plainWeapon = weapon is null
            ? null
            : new(weapon.TemplateId, weapon.QualitySeed == 0 ? 1u : weapon.QualitySeed, weapon.Durability);
        byte[] stats = ActorStats;
        if (_templates is not null)
        {
            try
            {
                if (_templates.Get(definition.Job) is { } template) stats = LocalEntryPackets.Stats(StatsFromTemplate(template));
            }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException or ArgumentException or KeyNotFoundException)
            {
                // 角色模板/成长目录不可用时回退到内置基础属性，保证假人投影不因资源准备时序中断。
                stats = ActorStats;
            }
        }
        // AreaState 第 0 位强制置 1（与真实玩家城镇投影一致）；使用观察者当前 live town/area 保证同屏 N24 区域一致。
        var view = new LocalCharacterView(definition.Id, definition.Name, definition.Job, definition.Level, definition.GrowType,
            Created: 1700000000u, Stats: stats, TutorialDone: true,
            Town: checked((byte)(liveTown ?? definition.Town)), Area: checked((byte)(liveArea ?? definition.Area)),
            X: x, Y: y, Direction: definition.Direction, AreaState: (byte)(3 | 1),
            Experience: 0, FatigueUsed: 0, FatigueLimit: 156, Weapon: plainWeapon)
        {
            ServerGroup = (byte)Client110ChannelDirectoryPackets.DefaultServerGroup,
            Channel = channel,
            Worn = worn,
            EquipmentSlotMask = (byte)(worn.Count == 0 ? 0 : 0x7F),
            ExpertJob = definition.Kind == "Disassembler" ? (byte)3 : (byte)0,
            ExpertExperience = 0
        };
        return view;
    }

    private static LocalStatsView StatsFromTemplate(LocalCharacterTemplate? template)
    {
        if (template is null) return new LocalStatsView(1000, 800, 50, 40, 35, 30, 0, 0, 0, 0, 50000, 10, 10, 100, 100, 100, 500, 100, 1000);
        var s = template.Stats;
        return new LocalStatsView(
            checked((uint)s.Get("hp_max")), checked((uint)s.Get("mp_max")), checked((ushort)s.Get("strength")), checked((ushort)s.Get("vitality")),
            checked((ushort)s.Get("intelligence")), checked((ushort)s.Get("spirit")), checked((short)s.Get("fire_resistance")), checked((short)s.Get("water_resistance")),
            checked((short)s.Get("dark_resistance")), checked((short)s.Get("light_resistance")), checked((uint)s.Get("inventory_limit")), checked((ushort)s.Get("hp_regen_speed")),
            checked((ushort)s.Get("mp_regen_speed")), checked((uint)s.Get("move_speed")), checked((ushort)s.Get("attack_speed")), checked((ushort)s.Get("cast_speed")),
            checked((ushort)s.Get("hit_recovery")), checked((ushort)s.Get("jump_power")), checked((uint)s.Get("weight")));
    }

    private IReadOnlyList<LocalEquipmentView> BuildWorn(FakePlayerDefinition definition)
    {
        var rows = new List<LocalEquipmentView>();
        if (_items is null)
        {
            if ((definition.EquipmentTemplateIds?.Length ?? 0) > 0 || (definition.AvatarTemplateIds?.Length ?? 0) > 0)
                throw new InvalidDataException("当前运行模式未加载装备资源，不能配置装备或装扮模板");
            return rows;
        }
        uint[] equipmentIds = definition.EquipmentTemplateIds is { Length: > 0 }
            ? definition.EquipmentTemplateIds
            : DefaultEquipmentFor(definition.Job);
        var distinctEquipment = equipmentIds.Distinct().ToArray();
        if (_items is LocalPvfItemTemplates pvfTemplates) pvfTemplates.Prepare(distinctEquipment);
        foreach (uint templateId in distinctEquipment)
        {
            var template = _items?.Get(templateId);
            if (template is null) throw new InvalidDataException($"假人装备模板不存在或未准备：{templateId}");
            if (template.Kind is not (LocalItemKind.Equipment or LocalItemKind.Weapon))
                throw new InvalidDataException($"假人装备模板不是装备：{templateId}");
            byte slot = checked((byte)template.WornSlot);
            if (slot is > 36 or 26 or 30 or 31 or 33)
                throw new InvalidDataException($"假人装备槽位不受支持：{templateId}");
            byte[] raw = new byte[119];
            // 使用模板真实耐久上限；武器摘要只携带强化等级，其他装备使用模板默认耐久。
            ushort durability = template.MaximumDurability == 0 ? (ushort)0 : template.MaximumDurability;
            uint qualitySeed = (uint)(100000 + (templateId % 800000));
            var view = new LocalEquipmentView(slot, templateId, qualitySeed, durability, raw)
            {
                Reinforcement = slot == 12 ? (byte)12 : (byte)0,
                Forge = slot == 12 ? (byte)8 : (byte)0
            };
            rows.Add(view);
        }
        uint[] avatarIds = definition.AvatarTemplateIds ?? [];
        foreach (uint templateId in avatarIds.Distinct())
        {
            if (_commerce is null) throw new InvalidDataException("假人装扮需要服务端商业资源目录");
            _commerce.PrepareGmSpecialItem(templateId);
            var product = _commerce.FindGmSpecialItem(templateId)
                ?? throw new InvalidDataException($"假人装扮模板不存在或不可用：{templateId}");
            var template = product.Template;
            if (template.Kind != LocalSpecialItemKind.Avatar || template.WornSlot > 11)
                throw new InvalidDataException($"假人装扮模板不是可穿戴装扮：{templateId}");
            var ability = product.Abilities.Where(row => row.Key != 255 && (row.Value & template.UsableJobs) != 0).OrderBy(row => row.Key).Select(row => row.Key).FirstOrDefault();
            if (!product.Abilities.ContainsKey(ability))
                throw new InvalidDataException($"假人装扮模板没有合法能力选项：{templateId}");
            var grant = LocalGiftSpecialRewards.Avatar(
                new LocalAvatarBoxProduct(template, product.Abilities) { Model = product.Model, ResourcePeriod = product.ResourcePeriod, AllowsUnselectedAbility = product.AllowsUnselectedAbility },
                ability, _clock(), (uint)(200000 + (templateId % 700000)));
            var asset = new LocalSpecialAsset(Guid.NewGuid(), grant.Template, Location: 3, Slot: grant.Template.WornSlot,
                grant.Attributes, grant.Core153, Avatar: grant.Avatar is { } a ? a with { DetailId = Guid.NewGuid() } : null);
            rows.Add(LocalSpecialAssetsModule.EquipmentView(asset, _clock()));
        }
        return rows.OrderBy(row => row.Slot).ToArray();
    }

    private static uint[] DefaultEquipmentFor(byte job)
    {
        uint weapon = job switch
        {
            0 or 9 => 101001075,       // 短剑
            1 or 7 => 102010879,       // 臂铠
            2 or 5 => 104000854,       // 左轮
            3 or 8 => 106030905,       // 法杖
            4 or 14 => 108000797,      // 光杖
            6 => 109000751,            // 匕首
            10 => 106040778,           // 扫把
            11 => 101031118,           // 巨剑
            12 => 101011250,           // 太刀
            13 => 114000449,           // 长枪
            15 => 116000339,           // 长刀
            16 => 117010194,           // 弓
            _ => 101001075
        };
        return
        [
            weapon,
            100090827, 100190750, 100140804, 100240752, 100290786,
            100313427, 100301703, 100323297, 100345839, 100353982, 100390894
        ];
    }

    private static bool IsEligibleViewer(LocalPlayerConnectionView view)
    {
        if (!view.Snapshot.Active || view.Account.Phase != LocalEntryPhase.TownReady
            || view.Account.Selected is not { } selected
            || !LocalEntryRules.Owns(view.Account, view.Identity.Session.Id)
            || !LocalChannelCatalog.IsTownChannel(view.Identity.ChannelId)
            || view.Channel.Kind != LocalChannelKind.Town || !view.Channel.Ready
            || view.Snapshot.Get<LocalDungeonState>() is { Phase: not LocalDungeonPhase.Idle }
            || view.Snapshot.Get<LocalTownRecovery>() is { } recovery && recovery.Current(view.Account)
            || LocalTownVisibility.PrivateRoom(selected.Town, selected.Area))
            return false;
        return true;
    }

    private static bool Matches(LocalPlayerConnectionView viewer, FakePlayerDefinition definition, HashSet<ushort> occupied, ushort town, ushort area)
        => definition.ChannelId == viewer.Identity.ChannelId
            && !occupied.Contains(definition.Id)
            && !LocalTownVisibility.PrivateRoom(town, area)
            && LocalTownVisibility.SharedArea(definition.Town, definition.Area, town, area);

    private static byte[] Frame(ushort opcode, byte[] body)
        => PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, 0, body);

    private async Task<bool> TrySendAsync(LocalPlayerConnectionView viewer, byte[] frame, Func<bool> guard, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(750));
            await _players.SendCompletedAsync(viewer.Identity, frame, guard, timeout.Token);
            return true;
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
        {
            return false;
        }
    }

    private void Advance(RuntimeFake fake, long nowMs)
    {
        var definition = fake.Definition;
        if (!definition.Enabled) return;
        // Kind=Stroll with waypoints: linear interpolation between stops, waiting WaitMilliseconds at each waypoint.
        if (definition.Kind == "Stroll" && definition.Waypoints is { Length: > 0 } waypoints)
        {
            if (fake.Waiting)
            {
                fake.Moving = false;
                fake.LastGrid = 5;
                if (nowMs >= fake.WaitUntilMs)
                {
                    fake.Waiting = false;
                    fake.WaypointIndex = (fake.WaypointIndex + 1) % waypoints.Length;
                    BeginWaypointSegment(fake, waypoints, nowMs);
                }
            }
            else
            {
                if (fake.SegmentEndMs == 0) BeginWaypointSegment(fake, waypoints, nowMs);
                if (nowMs >= fake.SegmentEndMs)
                {
                    fake.CurrentX = fake.SegmentToX;
                    fake.CurrentY = fake.SegmentToY;
                    fake.Moving = false;
                    fake.LastGrid = 5;
                    fake.Waiting = true;
                    fake.WaitUntilMs = fake.SegmentEndMs + Math.Max(0, waypoints[fake.WaypointIndex].WaitMilliseconds);
                }
                else
                {
                    double ratio = Math.Clamp((double)(nowMs - fake.SegmentStartMs) / Math.Max(1, fake.SegmentEndMs - fake.SegmentStartMs), 0, 1);
                    fake.CurrentX = (ushort)Math.Round(fake.SegmentFromX + (fake.SegmentToX - fake.SegmentFromX) * ratio);
                    fake.CurrentY = (ushort)Math.Round(fake.SegmentFromY + (fake.SegmentToY - fake.SegmentFromY) * ratio);
                    fake.Moving = true;
                    fake.LastGrid = fake.SegmentGrid;
                }
            }
        }
        else if (definition.MoveEnabled && definition.MoveRadius > 0)
        {
            // Legacy random strolling inside a radius around the configured spawn point (kept for existing configs).
            if (fake.NextMoveAtMs == 0) fake.NextMoveAtMs = nowMs + Math.Max(100, definition.MoveIntervalMs);
            if (nowMs >= fake.NextMoveAtMs)
            {
                if (!fake.HasTarget) ChooseTarget(fake);
                int dx = fake.TargetX - fake.CurrentX, dy = fake.TargetY - fake.CurrentY;
                double distance = Math.Sqrt((double)dx * dx + (double)dy * dy);
                if (distance < 1.0)
                {
                    fake.HasTarget = false; ChooseTarget(fake);
                    dx = fake.TargetX - fake.CurrentX; dy = fake.TargetY - fake.CurrentY;
                    distance = Math.Sqrt((double)dx * dx + (double)dy * dy);
                }
                int step = Math.Max(1, (int)((long)Math.Max(10, (int)definition.MoveSpeed) * Math.Max(100, definition.MoveIntervalMs) / 1000));
                int moveX = distance <= step ? dx : (int)Math.Round(dx * step / distance);
                int moveY = distance <= step ? dy : (int)Math.Round(dy * step / distance);
                if (moveX == 0 && moveY == 0)
                {
                    moveX = Math.Sign(dx) * Math.Min(step, Math.Abs(dx));
                    moveY = Math.Sign(dy) * Math.Min(step, Math.Abs(dy));
                }
                ushort nextX = (ushort)Math.Clamp(fake.CurrentX + moveX, 1, short.MaxValue);
                ushort nextY = (ushort)Math.Clamp(fake.CurrentY + moveY, 1, short.MaxValue);
                if (nextX == fake.CurrentX && nextY == fake.CurrentY) { fake.HasTarget = false; ChooseTarget(fake); }
                else
                {
                    fake.LastGrid = GridFromDelta(nextX - fake.CurrentX, nextY - fake.CurrentY);
                    fake.CurrentX = nextX; fake.CurrentY = nextY; fake.Moving = true;
                    if (nextX == fake.TargetX && nextY == fake.TargetY) fake.HasTarget = false;
                }
                fake.NextMoveAtMs = nowMs + Math.Max(100, definition.MoveIntervalMs);
            }
            else fake.Moving = false;
        }
        if (definition.ChatEnabled && definition.ChatMessages is { Length: > 0 } messages)
        {
            if (fake.NextChatAtMs == 0) fake.NextChatAtMs = nowMs + Math.Max(1000, definition.ChatIntervalMs);
            if (nowMs >= fake.NextChatAtMs)
            {
                string message = messages[fake.ChatIndex++ % messages.Length];
                fake.LastMessage = message;
                fake.ChatVersion++;
                fake.NextChatAtMs = nowMs + Math.Max(1000, definition.ChatIntervalMs);
            }
        }
    }

    private static void BeginWaypointSegment(RuntimeFake fake, FakeWaypoint[] waypoints, long nowMs)
    {
        var target = waypoints[fake.WaypointIndex % waypoints.Length];
        fake.SegmentFromX = fake.CurrentX;
        fake.SegmentFromY = fake.CurrentY;
        fake.SegmentToX = target.X;
        fake.SegmentToY = target.Y;
        int dx = target.X - fake.CurrentX, dy = target.Y - fake.CurrentY;
        double distance = Math.Sqrt((double)dx * dx + (double)dy * dy);
        int pixelsPerSecond = Math.Clamp((int)fake.Definition.PixelsPerSecond, 1, 2000);
        int duration = Math.Max(1, (int)Math.Round(distance * 1000 / pixelsPerSecond));
        fake.SegmentStartMs = nowMs;
        fake.SegmentEndMs = nowMs + duration;
        fake.SegmentGrid = target.GridDirection is >= 1 and <= 9 ? target.GridDirection : GridFromDelta(dx, dy);
        fake.LastGrid = fake.SegmentGrid;
        fake.Moving = distance >= 0.5;
        fake.Waiting = false;
    }

    private void ChooseTarget(RuntimeFake fake)
    {
        var definition = fake.Definition;
        int radius = definition.MoveRadius;
        int centerX = definition.X, centerY = definition.Y;
        int minX = Math.Max(1, centerX - radius), maxX = Math.Min(short.MaxValue, centerX + radius);
        int minY = Math.Max(1, centerY - radius), maxY = Math.Min(short.MaxValue, centerY + radius);
        for (int attempt = 0; attempt < 8; attempt++)
        {
            int x = _random.Next(minX, maxX + 1), y = _random.Next(minY, maxY + 1);
            if (Math.Abs(x - fake.CurrentX) + Math.Abs(y - fake.CurrentY) < Math.Max(8, radius / 3)) continue;
            fake.TargetX = (ushort)x;
            fake.TargetY = (ushort)y;
            fake.HasTarget = true;
            return;
        }
        fake.TargetX = (ushort)(minX + maxX) / 2 == fake.CurrentX ? (ushort)Math.Min(maxX, fake.CurrentX + Math.Max(1, radius)) : (ushort)centerX;
        fake.TargetY = (ushort)centerY;
        fake.HasTarget = true;
    }

    private static byte GridFromDelta(int dx, int dy)
    {
        // 小键盘轴（屏幕坐标）：1=左上,2=上,3=右上,4=左,5=停,6=右,7=左下,8=下,9=右下。
        if (dx == 0 && dy == 0) return 5;
        bool right = dx > 0, down = dy > 0;
        if (dx == 0) return down ? (byte)8 : (byte)2;
        if (dy == 0) return right ? (byte)6 : (byte)4;
        return down ? (right ? (byte)9 : (byte)7) : (right ? (byte)3 : (byte)1);
    }

    private RuntimeFake CreateRuntime(FakePlayerDefinition definition, long nowMs)
    {
        ushort durability = FullDurability(definition);
        var runtime = new RuntimeFake
        {
            Definition = definition,
            Version = ++_version,
            CurrentX = definition.X,
            CurrentY = definition.Y,
            NextMoveAtMs = nowMs + Math.Max(100, definition.MoveIntervalMs),
            NextChatAtMs = nowMs + Math.Max(1000, definition.ChatIntervalMs),
            LastKind = definition.Kind,
            Durability = durability,
            ShopId = Guid.NewGuid(),
            ShopOpen = definition.Kind == "Disassembler" && durability > 0
        };
        if (definition.Kind == "Stroll" && definition.Waypoints is { Length: > 0 } waypoints)
        {
            // 立即从起点走向第一个路点。
            runtime.WaypointIndex = 0;
            BeginWaypointSegment(runtime, waypoints, nowMs);
        }
        return runtime;
    }

    private FakePlayerDefinition Normalize(FakePlayerDefinition input, out ushort id)
    {
        id = input.Id;
        string name = (input.Name ?? "").Trim();
        var messages = (input.ChatMessages ?? []).Select(row => (row ?? "").Trim()).Where(row => row.Length > 0).ToArray();
        if (messages.Length > MaximumMessages) throw new InvalidDataException($"每个假人最多配置 {MaximumMessages} 条聊天语句");
        var equipment = (input.EquipmentTemplateIds ?? []).Distinct().ToArray();
        var avatars = (input.AvatarTemplateIds ?? []).Distinct().ToArray();
        if (equipment.Length > 24) throw new InvalidDataException("每个假人最多配置 24 件装备");
        if (avatars.Length > 24) throw new InvalidDataException("每个假人最多配置 24 件装扮");
        if (equipment.Any(id => id is 0 or uint.MaxValue)) throw new InvalidDataException("假人装备模板编号无效");
        if (avatars.Any(id => id is 0 or uint.MaxValue)) throw new InvalidDataException("假人装扮模板编号无效");
        // 装备与装扮模板 ID 仅在服务端资源目录可用时校验并投影外观；无资源目录的离线/单元测试环境保持空列表。
        if (messages.Any(row => row.Length >= 256 || row.Any(char.IsControl))) throw new InvalidDataException("假人聊天语句过长或包含控制字符");
        if (input.Town is 0 or > byte.MaxValue || input.Area > byte.MaxValue) throw new InvalidDataException("假人城镇/区域超出 110CN 城镇投影范围");
        if (input.Town == 38 && input.Area == 1) throw new InvalidDataException("赛丽亚房间(38/1)是私人房间，假人只能配置在公共城镇区域");
        if (input.Job > 16) throw new InvalidDataException("假人职业须为 0–16");
        if (input.Level is < 1 or > 110) throw new InvalidDataException("假人等级须为 1–110");
        if (input.GrowType > 0x35 || (input.GrowType & 15) > 5) throw new InvalidDataException("假人觉醒阶段/分支无效");
        if (!LocalChannelCatalog.IsTownChannel(input.ChannelId)) throw new InvalidDataException("假人只支持普通城镇频道（11–19、36）");
        if (input.Direction > 7) throw new InvalidDataException("假人朝向须为 0–7");
        if (input.X == 0 || input.Y == 0 || input.X > short.MaxValue || input.Y > short.MaxValue) throw new InvalidDataException("假人坐标须为 1–32767");
        if (input.MoveRadius > 2000) throw new InvalidDataException("假人移动半径须为 0–2000");
        if (input.MoveSpeed is < 10 or > 500) throw new InvalidDataException("假人移动速度须为 10–500");
        if (input.MoveIntervalMs is < 100 or > 10000) throw new InvalidDataException("假人移动间隔须为 100–10000 毫秒");
        if (input.ChatIntervalMs is < 1000 or > 3600000) throw new InvalidDataException("假人聊天间隔须为 1000–3600000 毫秒");
        string kind = (input.Kind ?? "Stand").Trim();
        if (kind.Length == 0) kind = "Stand";
        if (kind is not ("Stand" or "Stroll" or "Disassembler")) throw new InvalidDataException("假人行为须为 Stand、Stroll 或 Disassembler");
        var waypoints = input.Waypoints ?? [];
        if (waypoints.Any(point => point is null)) throw new InvalidDataException("假人路点不能为空");
        if (waypoints.Length > 128) throw new InvalidDataException("每个假人最多配置 128 个路点");
        if (kind == "Stroll" && waypoints.Length == 0) throw new InvalidDataException("巡街假人至少需要一个路点");
        if (kind != "Stroll" && waypoints.Length > 0) throw new InvalidDataException("只有巡街假人可以配置路点");
        if (waypoints.Any(point => point.X == 0 || point.Y == 0 || point.X > short.MaxValue || point.Y > short.MaxValue))
            throw new InvalidDataException("假人路点坐标须为 1–32767");
        if (waypoints.Any(point => point.WaitMilliseconds is < 0 or > 3600000)) throw new InvalidDataException("假人路点停留时长须为 0–3600000 毫秒");
        if (waypoints.Any(point => point.GridDirection > 9)) throw new InvalidDataException("假人路点方向须为 0–9");
        if (input.PixelsPerSecond is < 1 or > 2000) throw new InvalidDataException("假人巡街速度须为 1–2000 像素/秒");
        if (input.Speed is < 1 or > 1000) throw new InvalidDataException("假人动作速度须为 1–1000");
        if (input.MachineLevel is < 1 or > 11) throw new InvalidDataException("分解机等级须为 1–11");
        if (input.Fee > 0x7FFFFFFF) throw new InvalidDataException("分解机手续费超出范围");
        if (kind == "Disassembler" && _expertJobs is not null)
        {
            var profession = _expertJobs.FindJob(3);
            if (profession is null || input.MachineLevel > profession.Levels.Max(level => level.Level)
                || profession.Repairs.All(repair => repair.Level != input.MachineLevel)
                || profession.MaximumShopFee is not { } maxFee || input.Fee > maxFee)
                throw new InvalidDataException("分解机等级或手续费超出副职业规则");
        }
        return input with
        {
            Id = id,
            Name = name,
            ChatMessages = messages,
            EquipmentTemplateIds = equipment,
            AvatarTemplateIds = avatars,
            Kind = kind,
            Waypoints = waypoints,
            PixelsPerSecond = Math.Clamp(input.PixelsPerSecond, (ushort)1, (ushort)2000),
            Speed = Math.Clamp(input.Speed, (ushort)1, (ushort)1000),
            MachineLevel = Math.Clamp(input.MachineLevel, (byte)1, (byte)11)
        };
    }

    private void Validate(FakePlayerDefinition definition)
    {
        if (definition.Id is < FirstId or > LastId) throw new InvalidDataException($"假人编号须为 {FirstId}–{LastId}");
        if (string.IsNullOrEmpty(definition.Name)) throw new InvalidDataException("请填写假人名字");
        try { LocalEntryPackets.EncodeCharacterName(definition.Name); }
        catch (ProtocolException error) { throw new InvalidDataException("假人名字无效：" + error.Message); }
        if (_towns is not null && !_towns.AllowsPosition(definition.Town, definition.Area, definition.Level, definition.X, definition.Y))
            throw new InvalidDataException("当前资源不允许该假人位置（城镇/区域/等级/坐标不可用）");
        if (_towns is not null)
        {
            foreach (var point in definition.Waypoints)
                if (!_towns.AllowsPosition(definition.Town, definition.Area, definition.Level, point.X, point.Y))
                    throw new InvalidDataException($"当前资源不允许该假人路点位置（{point.X},{point.Y} 不在城镇可移动区）");
        }
        if (definition.Kind == "Disassembler")
        {
            if (definition.Town is 0 or > 255 || definition.Area > 255 || LocalTownVisibility.PrivateRoom(definition.Town, definition.Area))
                throw new InvalidDataException("分解机假人只能放在公共城镇区域");
            if (_expertJobs is not null && _expertJobs.FindJob(3) is null)
                throw new InvalidDataException("服务端未加载 3 号分解师副职业目录，无法配置分解机假人");
        }
        foreach (string message in definition.ChatMessages)
        {
            try { Client110SocialPackets.ChatNotice(3, definition.Id, message); }
            catch (ProtocolException error) { throw new InvalidDataException("假人聊天语句无效：" + error.Message); }
        }
        // Mode0 encodes the actor immediately so invalid field combinations fail at configuration time.
        if (_items is not null || (definition.EquipmentTemplateIds?.Length ?? 0) == 0 && (definition.AvatarTemplateIds?.Length ?? 0) == 0)
        {
            var view = BuildView(definition, checked((byte)definition.ChannelId), definition.X, definition.Y, definition.Town, definition.Area);
            _ = Client110EntryPackets.Mode0(view);
        }
    }

    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        if (!File.Exists(_path)) return;
        try
        {
            var persisted = JsonSerializer.Deserialize<PersistedFile>(File.ReadAllText(_path, Encoding.UTF8), FileJson);
            if (persisted is null) return;
            // 旧版配置文件没有 Enabled 字段时默认全局开启，保持向后兼容。
            _globalEnabled = persisted.Enabled;
            if (persisted.Players is null) return;
            long nowMs = _clock().ToUnixTimeMilliseconds();
            foreach (var row in persisted.Players)
            {
                try
                {
                    var normalized = Normalize(row, out ushort id);
                    normalized = normalized with { Id = id };
                    Validate(normalized);
                    if (id is < FirstId or > LastId || _fakes.ContainsKey(id) || _fakes.Count >= MaximumPlayers) continue;
                    _fakes[id] = CreateRuntime(normalized, nowMs);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    _log?.LogWarning("FakePlayerConfigEntryIgnored {Name}: {Reason}", row?.Name, error.Message);
                }
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _log?.LogWarning(error, "FakePlayerConfigLoadFailed");
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temp = _path + ".tmp";
        var file = new PersistedFile(1, _fakes.Values.OrderBy(row => row.Definition.Id).Select(row => row.Definition).ToArray(), _globalEnabled);
        File.WriteAllText(temp, JsonSerializer.Serialize(file, FileJson), new UTF8Encoding(false));
        File.Move(temp, _path, overwrite: true);
    }
}
