using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class FakePlayerTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Fake player configuration validates names coordinates chats and persists reload", Configuration);
        yield return ("Fake player projects N2 Mode0 and N23 to same-scene real viewer then N22 moves and N12 chat", VisibilityMovementAndChat);
        yield return ("Fake player GM admin saves lists speaks and deletes without touching real player sessions", AdminOperations);
        yield return ("Fake player movement stays inside radius and grid codes remain valid", MovementBounds);
        yield return ("Fake player global switch stops projection removes seen actors persists and blocks speech", GlobalSwitch);
        yield return ("Fake player guide kinds: stroll N546 waypoints, disassembler N525/N526 and channel load", GuideKinds);
        yield return ("Fake player nearby menu C10 kind15 returns ACK10 and N7 for a visible fake only", NearbyMenuInteractions);
        yield return ("Fake player C2147 name lookup and C8 mode3 inspect project real actor bytes only when visible", InspectInteractions);
        yield return ("Fake player disassembler C591 C235 C592 commits the real customer inventory fee and machine durability", DisassemblerInteractions);
    }

    private sealed record Publish(LocalAccountSnapshot Account, LocalChannelState Channel, LocalAssetsSnapshot? Assets = null) : SessionCommand;
    private sealed record Published(LocalAccountSnapshot Account, LocalChannelState Channel, LocalAssetsSnapshot? Assets = null) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => Assets is null ? [Account, Channel] : [Account, Channel, Assets];
    }
    private sealed class Executor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is LocalPartyAuthorityCommand)
            {
                var snapshot = context.Snapshot;
                var account = snapshot.Get<LocalAccountSnapshot>()!;
                bool accepted = LocalPartyAuthority.Ready(snapshot);
                return ValueTask.FromResult(new CommandEffect("LocalPartyAuthority", new LocalPartyAuthorityOutcome(accepted, account)));
            }
            if (command is LocalCharacterInfoCommand)
            {
                var account = context.Snapshot.Get<LocalAccountSnapshot>()!;
                return ValueTask.FromResult(new CommandEffect("LocalCharacterInfo", new LocalEntryOutcome(LocalEntryStatus.CharacterInfo, account)));
            }
            var seed = (Publish)command;
            return ValueTask.FromResult(new CommandEffect("FakeFixture", new Published(seed.Account, seed.Channel, seed.Assets)));
        }
    }
    private sealed class Viewer : IAsyncDisposable
    {
        public GameSession Session { get; } = new(16, new Executor());
        public List<WirePacket> Frames { get; } = [];
        public LocalPlayerConnectionBinding? Binding { get; set; }
        public LocalAccountSnapshot Account { get; private set; } = null!;
        public LocalChannelState Channel { get; private set; } = null!;
        public LocalAssetsSnapshot? Assets { get; set; }
        public async Task InitializeAsync(string account, ushort uid, string name, int channelId, ushort town, ushort area, ushort x = 450, ushort y = 234)
        {
            var stats = new Dictionary<string, long>
            {
                ["hp_max"] = 1000, ["mp_max"] = 800, ["strength"] = 50, ["vitality"] = 40, ["intelligence"] = 35, ["spirit"] = 30,
                ["fire_resistance"] = 0, ["water_resistance"] = 0, ["dark_resistance"] = 0, ["light_resistance"] = 0,
                ["inventory_limit"] = 50000, ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
                ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500, ["jump_power"] = 100, ["weight"] = 1000
            }.ToImmutableDictionary();
            var character = new LocalCharacter(uid, 0, name, 0, 110, 1, 1, new(stats), town, area, x, y, 5, 0, new string('A', 64))
            {
                Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Progression = LocalProgressionState.Empty with { Hp = 100, Mp = 100 } }
            };
            Account = new(account, Session.Id, 1, LocalEntryPhase.TownReady, [character], character);
            Channel = new(LocalChannelKind.Town, true) { SelectionGeneration = 1 };
            await PublishAsync();
        }
        public Task PublishAsync() => Session.SubmitAsync(new Publish(Account, Channel, Assets));
        public async Task SetPositionAsync(ushort town, ushort area, LocalEntryPhase? phase = null)
        {
            var c = Account.Selected! with { Town = town, Area = area };
            Account = Account with { Selected = c, Characters = [c], Phase = phase ?? Account.Phase };
            await PublishAsync();
        }
        public async Task SetChannelAsync(int channelId)
        {
            Channel = new LocalChannelState(LocalChannelKind.Town, true) { SelectionGeneration = 1 };
            await PublishAsync();
        }
        public async Task SetPlacementAsync(ushort town, ushort area)
        {
            Channel = new LocalChannelState(LocalChannelKind.Town, true, new LocalTownPoint(town, area, 450, 234, 5)) { SelectionGeneration = 1 };
            await PublishAsync();
        }
        public async Task BindAsync(LocalPlayerConnections players, int channelId, string principal = "cloud:1")
        {
            players.Register(Session);
            Binding = players.BindAuthenticated(Session, TransportKind.Game, principal, channelId,
                (raw, guard, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    if (guard?.Invoke() == false) throw new OperationCanceledException("stale");
                    Frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                }, () => { });
            players.Admit(Binding);
        }
        public async Task AdoptAsync(LocalAccountSnapshot account, LocalAssetsSnapshot? assets)
        {
            Account = account;
            Assets = assets;
            await PublishAsync();
        }
        public ValueTask DisposeAsync() => Session.DisposeAsync();
    }

    private static LocalFakePlayerService Service(string root, LocalPlayerConnections players, ILocalTownRoutes? towns = null, Func<DateTimeOffset>? clock = null)
        => new(root, players, towns, NullLogger<LocalFakePlayerService>.Instance, clock);

    private static string Root(string tag)
    {
        string root = Path.Combine(Program.Work, "fake-player-" + tag + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static FakePlayerDefinition Sample(string name = "假人甲", int channel = 19, ushort town = 38, ushort area = 0, ushort x = 520, ushort y = 230) => new()
    {
        Name = name, Job = 0, Level = 110, GrowType = 0x33, ChannelId = channel, Town = town, Area = area,
        X = x, Y = y, Direction = 5, Enabled = true, MoveEnabled = false, MoveRadius = 100, MoveSpeed = 100, MoveIntervalMs = 500,
        ChatEnabled = false, ChatMessages = [], ChatIntervalMs = 15000
    };

    private static async Task Configuration()
    {
        string root = Root("config");
        await using var players = new LocalPlayerConnections(8);
        var service = Service(root, players, new LooseTownRoutes());
        Check.Throws<InvalidDataException>(() => service.Set(Sample("")));
        Check.Throws<InvalidDataException>(() => service.Set(Sample("A")));
        Check.Throws<InvalidDataException>(() => service.Set(Sample("名字太长的假人测试一二三四五六七八")));
        Check.Throws<InvalidDataException>(() => service.Set(Sample("假人", area: 1)));
        Check.Throws<InvalidDataException>(() => service.Set(Sample("假人", channel: 23)));
        Check.Throws<InvalidDataException>(() => service.Set(Sample("假人", town: 0)));
        Check.Throws<InvalidDataException>(() => service.Set(Sample("假人", x: 0)));
        Check.Throws<InvalidDataException>(() => service.Set(Sample("假人") with { MoveRadius = 3000 }));
        Check.Throws<InvalidDataException>(() => service.Set(Sample("假人") with { MoveIntervalMs = 50 }));
        Check.Throws<InvalidDataException>(() => service.Set(Sample("假人") with { ChatMessages = ["a\u0001b"] }));
        var saved = service.Set(Sample("商人甲") with { ChatMessages = ["你好", "  ", "欢迎来到城镇"], ChatEnabled = true });
        Check.True(saved.Id is >= LocalFakePlayerService.FirstId and <= LocalFakePlayerService.LastId);
        Check.Equal(2, saved.ChatMessages.Length);
        Check.Throws<InvalidDataException>(() => service.Set(Sample("商人甲")));
        var second = service.Set(Sample("商人乙"));
        Check.True(second.Id != saved.Id);
        Check.True(File.Exists(service.ConfigPath));
        var reloaded = Service(root, players, new LooseTownRoutes());
        var list = reloaded.List();
        Check.Equal(2, list.Length);
        Check.Equal(saved.Name, list.Single(p => p.Id == saved.Id).Name);
        Check.Equal(2, list.Single(p => p.Id == saved.Id).ChatMessages.Length);
        Check.True(reloaded.Delete(saved.Id));
        Check.False(reloaded.Delete(saved.Id));
        Check.Equal(1, Service(root, players, new LooseTownRoutes()).List().Length);
    }

    private static async Task VisibilityMovementAndChat()
    {
        long nowMs = 1_800_000_000_000;
        var clock = () => DateTimeOffset.FromUnixTimeMilliseconds(nowMs);
        string root = Root("visibility");
        await using var players = new LocalPlayerConnections(8);
        await using var viewer = new Viewer();
        await viewer.InitializeAsync("cloud:1", 201, "真人甲", 19, 38, 0);
        players.Register(viewer.Session);
        viewer.Binding = players.BindAuthenticated(viewer.Session, TransportKind.Game, "cloud:1", 19,
            (raw, guard, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (guard?.Invoke() == false) throw new OperationCanceledException("stale");
                viewer.Frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, () => { });
        players.Admit(viewer.Binding);
        var service = Service(root, players, new LooseTownRoutes(), clock);
        var fake = service.Set(Sample("路人甲", 19, 38, 0, 520, 230) with { MoveEnabled = true, MoveRadius = 80, MoveIntervalMs = 500, MoveSpeed = 100, ChatEnabled = true, ChatMessages = ["大家好"], ChatIntervalMs = 5000 });
        await service.TickAsync();
        Check.Equal(2, viewer.Frames.Count);
        Check.Equal(LocalEntryPackets.RosterOpcode, viewer.Frames[0].Opcode);
        Check.Equal(LocalEntryPackets.TownOpcode, viewer.Frames[1].Opcode);
        var mode0 = viewer.Frames[0].Body;
        Check.Equal((byte)0, mode0[0]);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(mode0.AsSpan(1)));
        Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, mode0[3]);
        // actor id appears as U16 in mode0; ensure non-zero and equals fake id
        bool hasId = false;
        for (int i = 0; i + 1 < mode0.Length; i++) if (BinaryPrimitives.ReadUInt16LittleEndian(mode0.AsSpan(i)) == fake.Id) { hasId = true; break; }
        Check.True(hasId, "Mode0 must carry fake actor id");
        var townSnapshot = viewer.Frames[1].Body;
        Check.Equal((uint)38, BinaryPrimitives.ReadUInt32LittleEndian(townSnapshot));
        Check.Equal((uint)0, BinaryPrimitives.ReadUInt32LittleEndian(townSnapshot.AsSpan(4)));
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(townSnapshot.AsSpan(8)));
        Check.Equal(fake.Id, BinaryPrimitives.ReadUInt16LittleEndian(townSnapshot.AsSpan(10)));
        viewer.Frames.Clear();
        await service.TickAsync();
        Check.Equal(0, viewer.Frames.Count); // no duplicate enter frames
        nowMs += 600;
        await service.TickAsync();
        Check.Equal(1, viewer.Frames.Count);
        Check.Equal(Client110SocialPackets.MotionNoticeOpcode, viewer.Frames[0].Opcode);
        Check.Equal(fake.Id, BinaryPrimitives.ReadUInt16LittleEndian(viewer.Frames[0].Body));
        Check.True(viewer.Frames[0].Body[6] is >= 1 and <= 9 and not 5);
        Check.Equal((ushort)100, BinaryPrimitives.ReadUInt16LittleEndian(viewer.Frames[0].Body.AsSpan(7)));
        viewer.Frames.Clear();
        nowMs += 5000;
        await service.TickAsync();
        Check.True(viewer.Frames.Any(p => p.Opcode == Client110SocialPackets.ChatNoticeOpcode), "chat N12 expected");
        var chat = viewer.Frames.First(p => p.Opcode == Client110SocialPackets.ChatNoticeOpcode);
        Check.Equal((byte)3, chat.Body[0]);
        Check.Equal(fake.Id, BinaryPrimitives.ReadUInt16LittleEndian(chat.Body.AsSpan(1)));
        // Private room (38/1) and other channel must not receive fake frames.
        viewer.Frames.Clear();
        await viewer.SetPositionAsync(38, 1);
        await service.TickAsync();
        Check.Equal(0, viewer.Frames.Count);
        await viewer.SetPositionAsync(38, 0);
        await service.TickAsync();
        Check.Equal(2, viewer.Frames.Count);
        viewer.Frames.Clear();
        service.Delete(fake.Id);
        await service.TickAsync();
        Check.Equal(1, viewer.Frames.Count);
        Check.Equal((ushort)6, viewer.Frames[0].Opcode);
        Check.Equal(fake.Id, BinaryPrimitives.ReadUInt16LittleEndian(viewer.Frames[0].Body));
    }

    private static async Task AdminOperations()
    {
        string root = Root("admin");
        Guid database = Guid.NewGuid();
        await using var players = new LocalPlayerConnections(8);
        await using var viewer = new Viewer();
        await viewer.InitializeAsync("cloud:1", 201, "真人甲", 19, 38, 0);
        players.Register(viewer.Session);
        viewer.Binding = players.BindAuthenticated(viewer.Session, TransportKind.Game, "cloud:1", 19,
            (raw, guard, token) => { token.ThrowIfCancellationRequested(); viewer.Frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; }, () => { });
        players.Admit(viewer.Binding);
        var fakeService = Service(root, players, new LooseTownRoutes());
        using var service = new LocalGmOperatorService(root, new([], operatorAllAccounts: true), NullLogger<LocalGmOperatorService>.Instance, databaseId: database, fakePlayers: fakeService);
        await service.StartAsync(default);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var empty = await LocalGmOperatorService.CallAdminAsync(root, new LocalGmAdminRequest("fake-players"), timeout.Token, database);
            Check.Equal("Ok", empty.Status);
            Check.Equal(0, empty.FakePlayers!.Length);
            var saved = await LocalGmOperatorService.CallAdminAsync(root, new LocalGmAdminRequest("fake-player-set") { FakePlayer = Sample("管理员假人") }, timeout.Token, database);
            Check.Equal("Ok", saved.Status);
            var id = saved.FakePlayers!.Single().Id;
            Check.Equal("管理员假人", saved.FakePlayers!.Single().Name);
            await fakeService.TickAsync();
            Check.Equal(2, viewer.Frames.Count);
            var off = await LocalGmOperatorService.CallAdminAsync(root, new LocalGmAdminRequest("fake-players-enabled") { Enabled = false }, timeout.Token, database);
            Check.Equal("Ok", off.Status);
            Check.False(off.FakePlayersEnabled ?? true);
            var blockedSay = await LocalGmOperatorService.CallAdminAsync(root, new LocalGmAdminRequest("fake-player-say") { CharacterId = id, Text = "关闭时说话" }, timeout.Token, database);
            Check.Equal("Rejected", blockedSay.Status);
            var on = await LocalGmOperatorService.CallAdminAsync(root, new LocalGmAdminRequest("fake-players-enabled") { Enabled = true }, timeout.Token, database);
            Check.Equal("Ok", on.Status);
            Check.True(on.FakePlayersEnabled ?? false);
            var said = await LocalGmOperatorService.CallAdminAsync(root, new LocalGmAdminRequest("fake-player-say") { CharacterId = id, Text = "立即说话" }, timeout.Token, database);
            Check.Equal("Ok", said.Status);
            Check.Equal(1, said.SentCount);
            Check.True(viewer.Frames.Any(p => p.Opcode == Client110SocialPackets.ChatNoticeOpcode));
            var removed = await LocalGmOperatorService.CallAdminAsync(root, new LocalGmAdminRequest("fake-player-delete") { CharacterId = id }, timeout.Token, database);
            Check.Equal("Ok", removed.Status);
            Check.Equal(0, removed.FakePlayers!.Length);
            var rejected = await LocalGmOperatorService.CallAdminAsync(root, new LocalGmAdminRequest("fake-player-set") { FakePlayer = Sample("坏", area: 1) }, timeout.Token, database);
            Check.Equal("Rejected", rejected.Status);
        }
        finally { await service.StopAsync(default); }
    }

    private static async Task MovementBounds()
    {
        long nowMs = 1_800_000_000_000;
        string root = Root("move");
        await using var players = new LocalPlayerConnections(4);
        var service = Service(root, players, new LooseTownRoutes(), () => DateTimeOffset.FromUnixTimeMilliseconds(nowMs));
        var fake = service.Set(Sample("跑动甲", 19, 38, 0, 500, 250) with { MoveEnabled = true, MoveRadius = 40, MoveSpeed = 200, MoveIntervalMs = 100 });
        var runtime = typeof(LocalFakePlayerService).GetField("_fakes", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(service)!;
        for (int i = 0; i < 200; i++)
        {
            nowMs += 100;
            await service.TickAsync();
            var row = (System.Collections.IDictionary)runtime;
            var item = row[fake.Id]!;
            var x = (ushort)item.GetType().GetProperty("CurrentX")!.GetValue(item)!;
            var y = (ushort)item.GetType().GetProperty("CurrentY")!.GetValue(item)!;
            Check.True(x is >= 460 and <= 540 && y is >= 210 and <= 290, $"fake left radius: {x},{y}");
            var grid = (byte)item.GetType().GetProperty("LastGrid")!.GetValue(item)!;
            Check.True(grid is >= 1 and <= 9, "grid out of range");
        }
    }

    private static async Task GlobalSwitch()
    {
        long nowMs = 1_800_000_000_000;
        var clock = () => DateTimeOffset.FromUnixTimeMilliseconds(nowMs);
        string root = Root("global");
        await using var players = new LocalPlayerConnections(8);
        await using var viewer = new Viewer();
        await viewer.InitializeAsync("cloud:1", 201, "真人甲", 19, 38, 0);
        players.Register(viewer.Session);
        viewer.Binding = players.BindAuthenticated(viewer.Session, TransportKind.Game, "cloud:1", 19,
            (raw, guard, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (guard?.Invoke() == false) throw new OperationCanceledException("stale");
                viewer.Frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, () => { });
        players.Admit(viewer.Binding);
        var service = Service(root, players, new LooseTownRoutes(), clock);
        var fake = service.Set(Sample("全局甲", 19, 38, 0, 520, 230) with { MoveEnabled = true, MoveIntervalMs = 500, ChatEnabled = true, ChatMessages = ["你好"], ChatIntervalMs = 2000 });
        await service.TickAsync();
        Check.Equal(2, viewer.Frames.Count);
        Check.True(service.GlobalEnabled);
        viewer.Frames.Clear();
        var off = service.SetGlobalEnabledReply(false);
        Check.Equal("Ok", off.Status);
        Check.False(off.FakePlayersEnabled ?? true);
        Check.False(service.GlobalEnabled);
        Check.Equal(1, service.List().Length); // config retained
        await service.TickAsync();
        Check.Equal(1, viewer.Frames.Count);
        Check.Equal((ushort)6, viewer.Frames[0].Opcode);
        Check.Equal(fake.Id, BinaryPrimitives.ReadUInt16LittleEndian(viewer.Frames[0].Body));
        viewer.Frames.Clear();
        // While off, no movement or automatic chat is projected.
        nowMs += 5000;
        await service.TickAsync();
        Check.Equal(0, viewer.Frames.Count);
        var sayOff = await service.SayReplyAsync(fake.Id, "关闭时不应说话", default);
        Check.Equal("Rejected", sayOff.Status);
        Check.Equal(0, viewer.Frames.Count);
        // Persisted off state survives a restart.
        var reloaded = Service(root, players, new LooseTownRoutes(), clock);
        Check.False(reloaded.GlobalEnabled);
        Check.Equal(1, reloaded.List().Length);
        var on = reloaded.SetGlobalEnabledReply(true);
        Check.Equal("Ok", on.Status);
        Check.True(on.FakePlayersEnabled ?? false);
        await reloaded.TickAsync();
        Check.Equal(2, viewer.Frames.Count);
        Check.Equal(LocalEntryPackets.RosterOpcode, viewer.Frames[0].Opcode);
        Check.Equal(LocalEntryPackets.TownOpcode, viewer.Frames[1].Opcode);
        viewer.Frames.Clear();
        var sayOn = await reloaded.SayReplyAsync(fake.Id, "重新开启后说话", default);
        Check.Equal("Ok", sayOn.Status);
        Check.Equal(1, sayOn.SentCount);
        Check.Equal(1, viewer.Frames.Count);
        Check.Equal(Client110SocialPackets.ChatNoticeOpcode, viewer.Frames[0].Opcode);
        var unchanged = reloaded.SetGlobalEnabledReply(true);
        Check.Equal("Ok", unchanged.Status);
        Check.True(unchanged.FakePlayersEnabled ?? false);
    }

    private static async Task GuideKinds()
    {
        long nowMs = 1_800_000_000_000;
        var clock = () => DateTimeOffset.FromUnixTimeMilliseconds(nowMs);
        string root = Root("kinds");
        await using var players = new LocalPlayerConnections(8);
        await using var viewer = new Viewer();
        await viewer.InitializeAsync("cloud:1", 201, "真人甲", 19, 38, 0);
        players.Register(viewer.Session);
        viewer.Binding = players.BindAuthenticated(viewer.Session, TransportKind.Game, "cloud:1", 19,
            (raw, guard, token) => { token.ThrowIfCancellationRequested(); if (guard?.Invoke() == false) throw new OperationCanceledException("stale"); viewer.Frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; }, () => { });
        players.Admit(viewer.Binding);
        var service = Service(root, players, new LooseTownRoutes(), clock);
        var stroll = service.Set(Sample("巡街甲", 19, 38, 0, 520, 230) with { Kind = "Stroll", MoveEnabled = false, ChatEnabled = false, PixelsPerSecond = 100, Speed = 100, Waypoints = [new(620, 230, 1000, 0), new(620, 330, 500, 0)] });
        var shop = service.Set(Sample("分解机乙", 19, 38, 0, 700, 230) with { Kind = "Disassembler", MoveEnabled = false, ChatEnabled = false, MachineLevel = 1, Fee = 100 });
        await service.TickAsync();
        Check.Equal(4, viewer.Frames.Count); // 2 Mode0 + 1 shared N24 + N525
        Check.Equal(LocalEntryPackets.RosterOpcode, viewer.Frames[0].Opcode);
        Check.Equal(LocalEntryPackets.RosterOpcode, viewer.Frames[1].Opcode);
        Check.Equal(LocalEntryPackets.TownOpcode, viewer.Frames[2].Opcode);
        Check.Equal(LocalExpertJobShopPackets.OpenedOpcode, viewer.Frames[3].Opcode);
        // N24 carries both actors: count=2, ids include both.
        var town = viewer.Frames[2].Body;
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(town.AsSpan(8)));
        Check.Equal(stroll.Id, BinaryPrimitives.ReadUInt16LittleEndian(town.AsSpan(10)));
        Check.Equal(shop.Id, BinaryPrimitives.ReadUInt16LittleEndian(town.AsSpan(19)));
        viewer.Frames.Clear();
        // Advance 500ms: half way to first waypoint (100 px at 100px/s => 50 px), N546 motion for stroll.
        nowMs += 500;
        await service.TickAsync();
        var motion = viewer.Frames.Single(p => p.Opcode == Client110SocialPackets.MotionNoticeOpcode);
        Check.Equal(stroll.Id, BinaryPrimitives.ReadUInt16LittleEndian(motion.Body));
        Check.Equal((ushort)570, BinaryPrimitives.ReadUInt16LittleEndian(motion.Body.AsSpan(2)));
        Check.Equal((ushort)230, BinaryPrimitives.ReadUInt16LittleEndian(motion.Body.AsSpan(4)));
        Check.Equal((byte)6, motion.Body[6]);
        Check.Equal((ushort)100, BinaryPrimitives.ReadUInt16LittleEndian(motion.Body.AsSpan(7)));
        // Channel load counts enabled bots in channel 19.
        Check.Equal((uint)2, service.ChannelLoad(19));
        Check.Equal((uint)0, service.ChannelLoad(11));
        // Disable stroll and global? Disabling single fake removes it with N6 while shop stays.
        viewer.Frames.Clear();
        service.Set(stroll with { Enabled = false });
        await service.TickAsync();
        Check.True(viewer.Frames.Any(p => p.Opcode == 6 && BinaryPrimitives.ReadUInt16LittleEndian(p.Body) == stroll.Id));
        viewer.Frames.Clear();
        service.Delete(shop.Id);
        await service.TickAsync();
        Check.True(viewer.Frames.Any(p => p.Opcode == LocalExpertJobShopPackets.ClosedOpcode && BinaryPrimitives.ReadUInt16LittleEndian(p.Body) == shop.Id));
        Check.True(viewer.Frames.Any(p => p.Opcode == 6 && BinaryPrimitives.ReadUInt16LittleEndian(p.Body) == shop.Id));
    }

    private sealed class LooseTownRoutes : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => town == 38 && area == 1;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => town is >= 1 and <= 255 && x is > 0 and <= 32767 && y is > 0 and <= 32767;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => true;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
    }

    private sealed class StubHandler : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult("Stub"));
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    }

    private sealed class ShopTemplates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id) => id switch
        {
            EquipmentCraftTests.Armor => new(id, LocalItemKind.Equipment, 9, 64, 17, 1, 50, 1, ushort.MaxValue, new('A', 64)) { WornSlotIsNative = true },
            3033 or 3037 or 10100116 => new(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, new('A', 64)),
            _ => null
        };
    }

    private sealed class DisassemblyCatalog : ILocalExpertJobCatalog
    {
        public LocalExpertJobDefinition Definition { get; set; } = new(3, 193, [new(1, 20, 20)], [], [new(0, 100, 20, 20)], 300,
            [new(1, 10000, 300)], [new(2, 30000)], []) { MaximumShopFee = 1000 };
        public LocalExpertJobDefinition? FindJob(byte job) => job == 3 ? Definition : null;
        public LocalExpertJobRecipe? FindRecipe(uint id) => null;
        public LocalExpertJobRecipe? FindRecipe(byte job, uint index) => null;
        public LocalExpertJobCard? FindCard(uint id) => null;
        public LocalExpertJobDisassemblyQuote? QuoteDisassembly(uint template, byte machine, uint gold, byte state, Random random, bool selfService = true)
            => new([new(3037, 7), new(3033, 12)], 3, 1);
    }

    private sealed class DisassemblyCommerce : ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new NotSupportedException();
        public uint SalePrice(uint template) => 1000;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null)
            => new Dictionary<uint, uint> { { 3037, 999 }, { 3033, 999 }, { 3166, 999 }, { 10100116, 2 } };
        public void RequireNpc(LocalCharacter character, uint npc) => throw new NotSupportedException();
    }

    private sealed class MemoryAssetsStore : ILocalAssetsStore
    {
        public LocalAccountSnapshot Account { get; set; } = null!;
        public LocalAssetsSnapshot Assets { get; set; } = null!;
        public int PrepareCalls { get; private set; }
        public int CommitCount { get; set; }
        public Exception? PrepareFailure { get; set; }
        public LocalChannelTownScene? LastScene { get; private set; }
        public int ReadCalls { get; private set; }
        public LocalAssetsSnapshot? LastReadPrevious { get; private set; }
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => ReadAssetsAsync(expected, null, token);
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot? previous, CancellationToken token)
        {
            ReadCalls++;
            LastReadPrevious = previous;
            if (!LocalAssetsRules.SameAccountFacts(expected, Account) || !Assets.Current(expected))
                throw new LocalEntryLeaseException();
            return Task.FromResult(Assets);
        }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => PrepareGameplayChangeAsync(expected, before, expected.Selected!, next, token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
        {
            PrepareCalls++;
            if (PrepareFailure is not null) throw PrepareFailure;
            if (!LocalAssetsRules.SameAccountFacts(expected, Account) || !LocalItemRules.SameAssets(before, Assets))
                throw new LocalEntryLeaseException();
            var allocated = new HashSet<Guid>();
            Guid Allocate() { Guid id; do { id = Guid.NewGuid(); } while (!allocated.Add(id)); return id; }
            var materialized = LocalItemRules.WithItems(next, LocalItemRules.All(next)
                .Select(row => row.InstanceId == Guid.Empty ? row with { InstanceId = Allocate() } : row));
            long revision = checked(before.Revision + 1);
            bool shared = !LocalItemRules.SameSharedAssets(before, next) || !LocalItemRules.SameCashPurchases(before, next)
                || next.Premium != before.Premium || next.Cera != before.Cera || next.Mileage != before.Mileage
                || next.Summer2021 != before.Summer2021 || next.UniqueAvatarGauge != before.UniqueAvatarGauge
                || next.TreasureGauge != before.TreasureGauge || next.RentalPoints != before.RentalPoints
                || next.AccountCargoGold != before.AccountCargoGold || next.AccountCargoCapacity != before.AccountCargoCapacity;
            materialized = materialized with { Revision = revision, LastMove = next.LastMove, AccountRevision = shared ? checked(before.AccountRevision + 1) : before.AccountRevision };
            var character = nextCharacter with { Revision = revision };
            var proposed = LocalAssetsRules.ProposedGameplayAccount(expected, before, character, materialized);
            if (!LocalAssetsRules.MatchesMaterialization(before, next, materialized)) throw new InvalidDataException("Memory store materialization mismatch");
            LocalAssetsRules.Validate(materialized, proposed);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new MemoryAssetsWrite(this, proposed, materialized));
        }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareInventoryChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
            LocalCharacter character, LocalAssetsSnapshot next, LocalInventoryAction action, LocalChannelTownScene? scene, CancellationToken token)
        {
            LastScene = scene;
            return PrepareGameplayChangeAsync(expected, before, character, next, token);
        }
    }

    private sealed class MemoryAssetsWrite(MemoryAssetsStore store, LocalAccountSnapshot account, LocalAssetsSnapshot assets) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount => account;
        public LocalAssetsSnapshot ProposedAssets => assets;
        public void Commit() { store.Account = account; store.Assets = assets; store.CommitCount++; }
        public void Dispose() { }
    }

    private static WirePacket Request(ushort opcode, ushort sequence, byte[] body)
        => PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, sequence, body),
            TransportKind.Game, PacketDirection.ClientToServer);

    private static byte[] C2147Body(int actionType, int lookupMode, string targetName)
    {
        byte[] body = new byte[Client110PartyPackets.ExpandingPartyUserInfoRequestBytes];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(Client110PartyPackets.ExpandingPartyUserInfoHeaderBytes, 4), actionType);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(Client110PartyPackets.ExpandingPartyUserInfoHeaderBytes + 4, 4), lookupMode);
        body[Client110PartyPackets.ExpandingPartyUserInfoHeaderBytes + 8] = (byte)Client110ChannelDirectoryPackets.DefaultServerGroup;
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        System.Text.Encoding.GetEncoding(54936).GetBytes(targetName).CopyTo(body, Client110PartyPackets.ExpandingPartyUserInfoHeaderBytes + 9);
        return body;
    }

    private static byte[] DisassemblyBody(ushort owner, byte list, params ushort[] slots)
    {
        var writer = new PacketWriter(4 + slots.Length * 2).U16(owner).U8(list).U8((byte)slots.Length);
        foreach (ushort slot in slots) writer.U16(slot);
        return writer.Bytes();
    }

    private static async Task NearbyMenuInteractions()
    {
        string root = Root("nearby");
        await using var players = new LocalPlayerConnections(8);
        await using var viewer = new Viewer();
        await viewer.InitializeAsync("cloud:1", 201, "真人甲", 19, 38, 0);
        await viewer.BindAsync(players, 19);
        var service = Service(root, players, new LooseTownRoutes());
        await using var world = new LocalPartyWorld();
        var module = new LocalPartyModule(world, fakePlayers: service);
        var fake = service.Set(Sample("路人甲", 19, 38, 0, 520, 230));
        var wrongChannel = service.Set(Sample("别频道甲", 17, 38, 0, 530, 230));
        var wrongArea = service.Set(Sample("别区域甲", 19, 40, 0, 540, 230));
        var disabled = service.Set(Sample("停用甲", 19, 38, 0, 550, 230) with { Enabled = false });
        var sent = new List<WirePacket>();
        var context = new RouteContext(viewer.Session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { ChannelId = 19, Client110Bridge = true, NativePartyNotices = true, NativeChannelInformation = true, Players = players, OnlinePeers = () => [] };
        async Task<RouteResult> Click(ushort target, ushort seq)
        {
            sent.Clear();
            byte[] body = new PacketWriter(13).U16(target).U8(LocalPartyPeerPackets.NearbyMenuKind).U32(0).U16(0).U32(0).Bytes();
            return await module.HandleAsync(Request(10, seq, body), null, context, CancellationToken.None);
        }
        var accepted = await Click(fake.Id, 1);
        Check.Equal("LocalNearbyMenuQueued", accepted.Outcome);
        Check.Equal(2, sent.Count);
        Check.Equal((byte)1, sent[0].Class); Check.Equal((ushort)10, sent[0].Opcode); Check.Equal((ushort)1, sent[0].Sequence);
        Check.Bytes(new byte[] { 1 }, sent[0].Body);
        Check.Equal((byte)0, sent[1].Class); Check.Equal((ushort)7, sent[1].Opcode);
        Check.Equal(Client110PartyPackets.NearbyMenuBytes110, sent[1].Body.Length);
        Check.Equal(fake.Id, BinaryPrimitives.ReadUInt16LittleEndian(sent[1].Body.AsSpan(0, 2)));
        Check.Equal(LocalPartyPeerPackets.NearbyMenuKind, sent[1].Body[2]);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(sent[1].Body.AsSpan(3, 4)));
        Check.Equal(ushort.MaxValue, BinaryPrimitives.ReadUInt16LittleEndian(sent[1].Body.AsSpan(7, 2)));
        Check.Equal((ushort)201, BinaryPrimitives.ReadUInt16LittleEndian(sent[1].Body.AsSpan(9, 2)));
        foreach (var (target, tag) in new[] { (wrongChannel.Id, "channel"), (wrongArea.Id, "area"), (disabled.Id, "disabled"), ((ushort)201, "self"), ((ushort)60099, "unknown") })
        {
            var rejected = await Click(target, 2);
            Check.Equal("LocalNearbyMenuRejected", rejected.Outcome);
            Check.Equal(1, sent.Count);
            Check.Equal((byte)0, sent[0].Body[0]);
            Check.Equal((byte)15, sent[0].Body[3]);
            Check.True(tag.Length > 0);
        }
        service.SetGlobalEnabledReply(false);
        try
        {
            var rejected = await Click(fake.Id, 3);
            Check.Equal("LocalNearbyMenuRejected", rejected.Outcome);
            Check.Equal(1, sent.Count);
            Check.Equal((byte)0, sent[0].Body[0]);
        }
        finally { service.SetGlobalEnabledReply(true); }
        Check.Equal("LocalNearbyMenuQueued", (await Click(fake.Id, 4)).Outcome);
        Check.Equal(4, service.List().Length);
        Check.Equal(fake.Id, service.List().Single(row => row.Name == "路人甲").Id);
    }

    private static async Task InspectInteractions()
    {
        string root = Root("inspect");
        await using var players = new LocalPlayerConnections(8);
        await using var viewer = new Viewer();
        await viewer.InitializeAsync("cloud:1", 201, "真人甲", 19, 38, 0);
        await viewer.BindAsync(players, 19);
        var service = Service(root, players, new LooseTownRoutes());
        var fake = service.Set(Sample("查看目标甲", 19, 38, 0, 520, 230));
        var wrongChannel = service.Set(Sample("别频道乙", 17, 38, 0, 530, 230));
        var wrongArea = service.Set(Sample("别区域乙", 19, 40, 0, 540, 230));
        var disabled = service.Set(Sample("停用乙", 19, 38, 0, 550, 230) with { Enabled = false });
        var sent = new List<WirePacket>();
        RouteContext MakeContext(GameSession session, int channel = 19, IReadOnlyList<RouteContext>? peers = null) => new(session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { ChannelId = channel, Client110Bridge = true, NativePartyNotices = true, NativeChannelInformation = true, Players = players, OnlinePeers = () => peers ?? [] };
        var context = MakeContext(viewer.Session);
        var handler = Client110BridgeModule.Routes(fakePlayers: service).Single(route => route.Key.Opcode == Client110PartyPackets.ExpandingPartyUserInfoOpcode).Value;
        async Task<RouteResult> Query(string name, int lookupMode = 0, ushort seq = 1, RouteContext? source = null)
        {
            sent.Clear();
            return await handler.HandleAsync(Request(Client110PartyPackets.ExpandingPartyUserInfoOpcode, seq, C2147Body(0, lookupMode, name)), source ?? context, CancellationToken.None);
        }
        var projected = await Query(fake.Name);
        Check.Equal("Client110ExpandingPartyUserInfoProjected", projected.Outcome);
        var ack = sent.Single(frame => frame is { Class: 1, Opcode: Client110PartyPackets.ExpandingPartyUserInfoOpcode });
        Check.Equal((byte)1, ack.Body[0]);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(1, 4)));
        Check.Equal((uint)fake.Id, BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(5, 4)));
        Check.True(service.TryGetInspectionView(context, fake.Id, out var inspection));
        var expectedView = inspection.View with { ServerGroup = (byte)Client110ChannelDirectoryPackets.DefaultServerGroup, Channel = 19 };
        byte[] mode0 = Client110EntryPackets.Mode0(expectedView);
        byte[] mode3 = Client110EntryPackets.Mode3(expectedView);
        Check.Bytes(Client110PartyPackets.ExpandingPartyUserInfoInspectAck110(fake.Id, mode0, mode3), ack.Body);
        Check.Equal((byte)0, mode0[0]); Check.Equal((byte)19, mode0[4]);
        Check.Equal((byte)3, mode3[0]); Check.Equal((byte)19, mode3[4]);
        Check.True(mode0.Length > 200 && mode3.Length > 100);
        var selfName = await Query("真人甲");
        Check.Equal("Client110ExpandingPartyUserInfoProjected", selfName.Outcome);
        var selfAck = sent.Single(frame => frame is { Class: 1, Opcode: 2147 });
        Check.Equal((byte)1, selfAck.Body[0]);
        Check.Equal((uint)201, BinaryPrimitives.ReadUInt32LittleEndian(selfAck.Body.AsSpan(5, 4)));
        foreach (var (name, lookup, tag) in new[] { ("不存在的假人", 0, "unknown"), (wrongChannel.Name, 0, "channel"), (wrongArea.Name, 0, "area"), (disabled.Name, 0, "disabled"), (fake.Name, 1, "adventure") })
        {
            var missing = await Query(name, lookup, 2);
            Check.Equal("Client110ExpandingPartyUserInfoNotFound", missing.Outcome);
            var failAck = sent.Single(frame => frame is { Class: 1, Opcode: 2147 });
            Check.Bytes(new byte[] { 0, 1, 0 }, failAck.Body);
            Check.True(tag.Length > 0);
        }
        service.SetGlobalEnabledReply(false);
        try
        {
            var off = await Query(fake.Name, 0, 3);
            Check.Equal("Client110ExpandingPartyUserInfoNotFound", off.Outcome);
            Check.Bytes(new byte[] { 0, 1, 0 }, sent.Single().Body);
        }
        finally { service.SetGlobalEnabledReply(true); }
        await using var realPeer = new Viewer();
        await realPeer.InitializeAsync("cloud:2", 203, fake.Name, 19, 38, 0);
        var peerContext = MakeContext(realPeer.Session);
        var priority = await Query(fake.Name, 0, 4, MakeContext(viewer.Session, peers: [peerContext]));
        Check.Equal("Client110ExpandingPartyUserInfoProjected", priority.Outcome);
        Check.Equal((uint)203, BinaryPrimitives.ReadUInt32LittleEndian(sent.Single(frame => frame is { Class: 1, Opcode: 2147 }).Body.AsSpan(5, 4)));
        // C8 mode3 on a visible fake projects Mode0 then Mode3 N2 frames.
        sent.Clear();
        var c8 = await LocalCharacterInfoModule.HandleAsync(context, fake.Id, CancellationToken.None, fakePlayers: service);
        Check.Equal("LocalCharacterInfoProjected", c8.Outcome);
        var frames = sent.Where(frame => frame is { Class: 0, Opcode: 2 }).ToArray();
        Check.Equal(2, frames.Length);
        Check.Equal((byte)0, frames[0].Body[0]); Check.Equal((byte)3, frames[1].Body[0]);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(frames[0].Body.AsSpan(1, 2)));
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(frames[1].Body.AsSpan(1, 2)));
        Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, frames[0].Body[3]);
        Check.Equal((byte)19, frames[0].Body[4]); Check.Equal((byte)19, frames[1].Body[4]);
        Check.Bytes(mode0, frames[0].Body);
        Check.Bytes(mode3, frames[1].Body);
        foreach (ushort target in new ushort[] { 60099, wrongChannel.Id, wrongArea.Id, disabled.Id })
        {
            sent.Clear();
            var unavailable = await LocalCharacterInfoModule.HandleAsync(context, target, CancellationToken.None, fakePlayers: service);
            Check.Equal("LocalCharacterInfoUnavailable", unavailable.Outcome);
            Check.True(!sent.Any(frame => frame.Opcode == 2));
            Check.True(sent.Any(frame => frame is { Class: 0, Opcode: 488 }));
        }
        service.SetGlobalEnabledReply(false);
        try
        {
            sent.Clear();
            var off = await LocalCharacterInfoModule.HandleAsync(context, fake.Id, CancellationToken.None, fakePlayers: service);
            Check.Equal("LocalCharacterInfoUnavailable", off.Outcome);
            Check.True(!sent.Any(frame => frame.Opcode == 2));
        }
        finally { service.SetGlobalEnabledReply(true); }
    }

    private static async Task DisassemblerInteractions()
    {
        string root = Root("shop");
        await using var players = new LocalPlayerConnections(8);
        await using var viewer = new Viewer();
        await viewer.InitializeAsync("cloud:1", 201, "分解客户", 19, 38, 0, 450, 234);
        await viewer.BindAsync(players, 19);
        var templates = new ShopTemplates();
        var catalog = new DisassemblyCatalog();
        var commerce = new DisassemblyCommerce();
        var clock = () => DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var service = new LocalFakePlayerService(root, players, new LooseTownRoutes(), NullLogger<LocalFakePlayerService>.Instance, clock,
            items: templates, commerce: null, templates: null, expertJobs: catalog);
        var fake = service.Set(Sample("分解机丙", 19, 38, 0, 700, 230) with { Kind = "Disassembler", MoveEnabled = false, ChatEnabled = false, MachineLevel = 1, Fee = 100, EquipmentTemplateIds = [EquipmentCraftTests.Armor] });
        await service.TickAsync();
        Check.True(viewer.Frames.Any(frame => frame is { Class: 0, Opcode: 525 }));
        viewer.Frames.Clear();
        var equipment = templates.Get(EquipmentCraftTests.Armor)!;
        LocalItemAsset Source(ushort slot) => new(Guid.NewGuid(), equipment, 1, 0, slot, new(100000, 40), new byte[119].ToImmutableArray(), []);
        var source1 = Source(9);
        viewer.Assets = new LocalAssetsSnapshot(viewer.Account.OwnerGuid, viewer.Account.Epoch, viewer.Account.Selected!.Id, viewer.Account.Selected!.Revision, [])
        { Gold = 1000, Items = [source1] };
        await viewer.PublishAsync();
        LocalAssetsRules.Validate(viewer.Assets, viewer.Account);
        var store = new MemoryAssetsStore { Account = viewer.Account, Assets = viewer.Assets };
        var preparedIds = new List<uint>();
        var module = new LocalExpertJobShopModule(null!, catalog, templates, null!, commerce, new FixedClock())
        {
            FakeAssets = store, FakePlayers = service, PrepareDisassembly = ids => { preparedIds.AddRange(ids); }
        };
        var routes = module.Routes([
            new(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, 235), new StubHandler()),
            new(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, 593), new StubHandler())
        ]).ToDictionary(route => route.Key.Opcode, route => route.Value);
        var sent = new List<WirePacket>();
        var context = new RouteContext(viewer.Session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { ChannelId = 19, Client110Bridge = true, NativePartyNotices = true, NativeChannelInformation = true, Players = players, OnlinePeers = () => [] };
        async Task<RouteResult> Send(ushort opcode, ushort seq, byte[] body)
        {
            sent.Clear();
            return await routes[opcode].HandleAsync(Request(opcode, seq, body), context, CancellationToken.None);
        }
        static (uint Gold, int Durability, List<(ushort Slot, uint Template, uint Granted)> Grants) ParseAck(WirePacket ack)
        {
            byte[] b = ack.Body;
            Check.Equal((byte)1, b[0]);
            int count = b[1];
            int at = 2 + count * 2;
            at += 1; // list
            at += 2; // owner
            int grants = b[at++];
            var rows = new List<(ushort Slot, uint Template, uint Granted)>();
            for (int i = 0; i < grants; i++)
            {
                rows.Add((BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at, 2)), BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at + 2, 4)), BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at + 6, 4))));
                at += 10;
            }
            uint gold = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at, 4));
            int durability = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at + 4, 4));
            return (gold, durability, rows);
        }
        void CheckRejected(ushort opcode, WirePacket ack)
        {
            Check.Equal((byte)1, ack.Class); Check.Equal(opcode, ack.Opcode);
            Check.Bytes(new byte[] { 0, 19, 0 }, ack.Body);
        }
        // Enter the fake disassembler: ACK591 carries the live level, fee and machine durability.
        var entered = await Send(591, 1, new PacketWriter().U16(fake.Id).Bytes());
        Check.Equal("LocalExpertJobShopEntered", entered.Outcome);
        var enterAck = sent.Single(frame => frame is { Class: 1, Opcode: 591 });
        Check.Equal((ushort)1, enterAck.Sequence);
        Check.Equal(11, enterAck.Body.Length);
        Check.Equal((byte)1, enterAck.Body[0]); Check.Equal((byte)0, enterAck.Body[1]); Check.Equal((byte)1, enterAck.Body[2]);
        Check.Equal(100, BinaryPrimitives.ReadInt32LittleEndian(enterAck.Body.AsSpan(3)));
        Check.Equal(300, BinaryPrimitives.ReadInt32LittleEndian(enterAck.Body.AsSpan(7)));
        Check.True(viewer.Session.Snapshot.Get<LocalFakeDisassemblerVisit>() is { Active: true, Keeper: var keeper, Fee: 100 } && keeper == fake.Id);
        Check.True(viewer.Session.Snapshot.Get<LocalExpertJobShopState>() is null);
        Check.True(service.TryGetDisassembler(context, fake.Id, out var quote0));
        Check.Equal((ushort)300, quote0.Durability);
        // First real customer disassembly.
        var first = await Send(235, 2, DisassemblyBody(fake.Id, 0, 9));
        Check.Equal("LocalExpertJobShopServed", first.Outcome);
        var ack1 = sent.First(frame => frame is { Class: 1, Opcode: 235 });
        Check.Equal((ushort)2, ack1.Sequence);
        var parsed1 = ParseAck(ack1);
        Check.Equal(900u, parsed1.Gold); Check.Equal(297, parsed1.Durability);
        Check.True(parsed1.Grants.SequenceEqual(new (ushort, uint, uint)[] { (363, 3033, 12), (367, 3037, 7), (370, 10100116, 2) }));
        Check.True(sent.Any(frame => frame is { Class: 0, Opcode: 14 }));
        Check.True(sent.Any(frame => frame is { Class: 0, Opcode: 2 }));
        Check.True(!sent.Any(frame => frame.Opcode is 203 or 531 or 205));
        Check.Equal(1, store.CommitCount);
        Check.Equal(900L, store.Assets.Gold);
        Check.Equal(1, store.Assets.AccountRevision);
        Check.Equal(2L, store.Assets.Revision);
        Check.Equal(2L, store.Account.Selected!.Revision);
        Check.Equal(1L, store.Account.AssetRevision);
        Check.True(!store.Assets.Items.Any(row => row.InstanceId == source1.InstanceId));
        var products1 = store.Assets.Items.Where(row => row.Location == 0 && row.Template.TemplateId is 3033 or 3037 or 10100116).OrderBy(row => row.Slot).ToArray();
        Check.Equal(3, products1.Length);
        Check.Equal((ushort)363, products1[0].Slot); Check.Equal(12u, products1[0].Count); Check.Equal(3033u, products1[0].Template.TemplateId);
        Check.Equal((ushort)367, products1[1].Slot); Check.Equal(7u, products1[1].Count); Check.Equal(3037u, products1[1].Template.TemplateId);
        Check.Equal((ushort)370, products1[2].Slot); Check.Equal(2u, products1[2].Count); Check.Equal(10100116u, products1[2].Template.TemplateId);
        Check.True(products1.All(row => row.InstanceId != Guid.Empty));
        Check.True(ReferenceEquals(viewer.Session.Snapshot.Get<LocalAccountSnapshot>(), store.Account));
        Check.True(ReferenceEquals(viewer.Session.Snapshot.Get<LocalAssetsSnapshot>(), store.Assets));
        Check.True(store.Account.Selected.Gameplay.ExpertJob is null);
        Check.True(service.TryGetDisassembler(context, fake.Id, out var quote1));
        Check.Equal((ushort)297, quote1.Durability);
        Check.True(preparedIds.Contains(equipment.TemplateId));
        var sharedIds = products1.Select(row => row.InstanceId).ToArray();
        // Movement/position saves advance the character revision while the published asset
        // snapshot stays at the last asset commit. Disassembly must read durable inventory
        // instead of rejecting with a stale cached revision.
        var stalePublished = store.Assets;
        var moved = store.Account.Selected! with { Revision = store.Account.Selected!.Revision + 1, X = 470 };
        store.Account = store.Account with { Selected = moved, Characters = [moved] };
        store.Assets = store.Assets with { Revision = moved.Revision };
        await viewer.AdoptAsync(store.Account, stalePublished);
        Check.Equal(moved.Revision, viewer.Account.Selected!.Revision);
        Check.Equal(stalePublished.Revision, viewer.Assets!.Revision);
        Check.False(stalePublished.Current(viewer.Account));
        var readsBefore = store.ReadCalls;
        // Second source merges into the same shared stacks with incremental grants.
        var source2 = Source(10);
        store.Assets = store.Assets with { Items = store.Assets.Items.Add(source2) };
        preparedIds.Clear();
        var second = await Send(235, 3, DisassemblyBody(fake.Id, 0, 10));
        Check.Equal("LocalExpertJobShopServed", second.Outcome);
        Check.Equal(readsBefore + 1, store.ReadCalls);
        Check.True(store.LastReadPrevious is null);
        var parsed2 = ParseAck(sent.First(frame => frame is { Class: 1, Opcode: 235 }));
        Check.Equal(800u, parsed2.Gold); Check.Equal(294, parsed2.Durability);
        Check.True(parsed2.Grants.SequenceEqual(new (ushort, uint, uint)[] { (363, 3033, 12), (367, 3037, 7), (370, 10100116, 2) }));
        Check.Equal(2, store.CommitCount);
        Check.Equal(800L, store.Assets.Gold);
        Check.Equal(3, store.Assets.Items.Count(row => row.Location == 0));
        Check.Equal(24u, store.Assets.Items.Single(row => row.Template.TemplateId == 3033).Count);
        Check.Equal(14u, store.Assets.Items.Single(row => row.Template.TemplateId == 3037).Count);
        Check.Equal(4u, store.Assets.Items.Single(row => row.Template.TemplateId == 10100116).Count);
        Check.True(sharedIds.SequenceEqual(store.Assets.Items.Where(row => row.Location == 0).OrderBy(row => row.Slot).Select(row => row.InstanceId)));
        Check.Equal(2L, store.Assets.AccountRevision);
        Check.Equal(4L, store.Assets.Revision);
        Check.Equal(4L, store.Account.Selected!.Revision);
        Check.True(ReferenceEquals(viewer.Session.Snapshot.Get<LocalAccountSnapshot>(), store.Account));
        Check.True(ReferenceEquals(viewer.Session.Snapshot.Get<LocalAssetsSnapshot>(), store.Assets));
        Check.Equal((ushort)294, service.TryGetDisassembler(context, fake.Id, out var quote2) ? quote2.Durability : (ushort)0);
        // Absent source slot and pet list are rejected without changing assets or durability.
        var absent = await Send(235, 4, DisassemblyBody(fake.Id, 0, 20));
        Check.Equal("LocalExpertJobShopRejected", absent.Outcome);
        CheckRejected(235, sent.Single());
        var petList = await Send(235, 5, DisassemblyBody(fake.Id, 47, 10));
        Check.Equal("LocalExpertJobShopRejected", petList.Outcome);
        CheckRejected(235, sent.Single());
        // Enchant requests against the fake are rejected; no real shop is created.
        var enchantBody = new PacketWriter().U16(fake.Id).U32(0).U8(2).U8(0).U16(0).U8(0).U16(0).Bytes();
        var enchant = await Send(593, 6, enchantBody);
        Check.Equal("LocalExpertJobShopRejected", enchant.Outcome);
        CheckRejected(593, sent.Single());
        Check.Equal(2, store.CommitCount);
        Check.Equal((ushort)294, service.TryGetDisassembler(context, fake.Id, out var quote3) ? quote3.Durability : (ushort)0);
        Check.True(viewer.Session.Snapshot.Get<LocalFakeDisassemblerVisit>() is { Active: true });
        // Insufficient gold is rejected by the same wallet rule as a real shop.
        await viewer.AdoptAsync(store.Account, store.Assets with { Gold = 50 });
        var poor = await Send(235, 7, DisassemblyBody(fake.Id, 0, 10));
        Check.Equal("LocalExpertJobShopRejected", poor.Outcome);
        CheckRejected(235, sent.Single());
        Check.Equal(2, store.CommitCount);
        await viewer.AdoptAsync(store.Account, store.Assets);
        // Store preparation failures reject cleanly and never consume machine durability.
        foreach (var failure in new Exception[] { new InvalidDataException("simulated prepare failure"), new LocalEntryPersistenceException("prepare", new IOException("simulated")) })
        {
            store.PrepareFailure = failure;
            try
            {
                var failed = await Send(235, 8, DisassemblyBody(fake.Id, 0, 10));
                Check.Equal("LocalExpertJobShopRejected", failed.Outcome);
                CheckRejected(235, sent.Single());
                Check.Equal(2, store.CommitCount);
                Check.True(service.TryGetDisassembler(context, fake.Id, out var still) && still.Durability == 294);
                Check.True(ReferenceEquals(viewer.Session.Snapshot.Get<LocalAssetsSnapshot>(), store.Assets));
            }
            finally { store.PrepareFailure = null; }
        }
        // C592 closes this viewer's quotation; the fake machine stays deployed and can be re-entered.
        var closed = await Send(592, 9, [0]);
        Check.Equal("LocalExpertJobShopClosed", closed.Outcome);
        Check.Equal(0, sent.Count);
        Check.True(viewer.Session.Snapshot.Get<LocalFakeDisassemblerVisit>() is { Active: false });
        Check.True(service.TryGetDisassembler(context, fake.Id, out var quote4) && quote4.Durability == 294);
        var afterClose = await Send(235, 10, DisassemblyBody(fake.Id, 0, 10));
        Check.Equal("LocalExpertJobShopRejected", afterClose.Outcome);
        CheckRejected(235, sent.Single());
        Check.Equal(2, store.CommitCount);
        Check.Equal("LocalExpertJobShopEntered", (await Send(591, 11, new PacketWriter().U16(fake.Id).Bytes())).Outcome);
        Check.Equal(294, BinaryPrimitives.ReadInt32LittleEndian(sent.Single(frame => frame is { Class: 1, Opcode: 591 }).Body.AsSpan(7)));
        store.Assets = store.Assets with { Items = store.Assets.Items.Add(Source(11)) };
        await viewer.AdoptAsync(store.Account, store.Assets);
        var third = await Send(235, 12, DisassemblyBody(fake.Id, 0, 11));
        Check.Equal("LocalExpertJobShopServed", third.Outcome);
        var parsed3 = ParseAck(sent.First(frame => frame is { Class: 1, Opcode: 235 }));
        Check.Equal(700u, parsed3.Gold); Check.Equal(291, parsed3.Durability);
        Check.Equal(3, store.CommitCount);
        // GM resets rebuild runtime durability and invalidate the previous quotation.
        var updated = service.Set(fake with { Fee = 200 });
        Check.Equal(fake.Id, updated.Id);
        store.Assets = store.Assets with { Items = store.Assets.Items.Add(Source(12)) };
        await viewer.AdoptAsync(store.Account, store.Assets);
        var stale = await Send(235, 13, DisassemblyBody(fake.Id, 0, 12));
        Check.Equal("LocalExpertJobShopRejected", stale.Outcome);
        CheckRejected(235, sent.Single());
        Check.Equal(3, store.CommitCount);
        Check.True(service.TryGetDisassembler(context, fake.Id, out var reset) && reset.Durability == 300 && reset.Fee == 200);
        var reentered = await Send(591, 14, new PacketWriter().U16(fake.Id).Bytes());
        Check.Equal("LocalExpertJobShopEntered", reentered.Outcome);
        var reAck = sent.Single(frame => frame is { Class: 1, Opcode: 591 });
        Check.Equal(200, BinaryPrimitives.ReadInt32LittleEndian(reAck.Body.AsSpan(3)));
        Check.Equal(300, BinaryPrimitives.ReadInt32LittleEndian(reAck.Body.AsSpan(7)));
        var fourth = await Send(235, 15, DisassemblyBody(fake.Id, 0, 12));
        Check.Equal("LocalExpertJobShopServed", fourth.Outcome);
        var parsed4 = ParseAck(sent.First(frame => frame is { Class: 1, Opcode: 235 }));
        Check.Equal(500u, parsed4.Gold); Check.Equal(297, parsed4.Durability);
        Check.Equal(4, store.CommitCount);
        // Insufficient machine durability rejects without touching the customer or the machine.
        catalog.Definition = catalog.Definition with { Repairs = [new(1, 10000, 2)], InitialDurability = 2 };
        var weak = service.Set(Sample("低耐久分解机", 19, 38, 0, 760, 230) with { Kind = "Disassembler", MoveEnabled = false, ChatEnabled = false, MachineLevel = 1, Fee = 10, EquipmentTemplateIds = [EquipmentCraftTests.Armor] });
        Check.Equal("LocalExpertJobShopEntered", (await Send(591, 16, new PacketWriter().U16(weak.Id).Bytes())).Outcome);
        Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(sent.Single(frame => frame is { Class: 1, Opcode: 591 }).Body.AsSpan(7)));
        store.Assets = store.Assets with { Items = store.Assets.Items.Add(Source(13)) };
        await viewer.AdoptAsync(store.Account, store.Assets);
        var tooWeak = await Send(235, 17, DisassemblyBody(weak.Id, 0, 13));
        Check.Equal("LocalExpertJobShopRejected", tooWeak.Outcome);
        CheckRejected(235, sent.Single());
        Check.Equal(4, store.CommitCount);
        Check.True(service.TryGetDisassembler(context, weak.Id, out var weakQuote) && weakQuote.Durability == 2);
        // Machine reaching zero durability closes the stall, projects N526 and blocks re-entry.
        catalog.Definition = catalog.Definition with { Repairs = [new(1, 10000, 3)], InitialDurability = 3 };
        var fragile = service.Set(Sample("耗尽分解机", 19, 38, 0, 780, 230) with { Kind = "Disassembler", MoveEnabled = false, ChatEnabled = false, MachineLevel = 1, Fee = 10, EquipmentTemplateIds = [EquipmentCraftTests.Armor] });
        await service.TickAsync();
        viewer.Frames.Clear();
        var source3 = Source(14);
        store.Assets = store.Assets with { Items = store.Assets.Items.Add(source3) };
        await viewer.AdoptAsync(store.Account, store.Assets);
        Check.Equal("LocalExpertJobShopEntered", (await Send(591, 18, new PacketWriter().U16(fragile.Id).Bytes())).Outcome);
        Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(sent.Single(frame => frame is { Class: 1, Opcode: 591 }).Body.AsSpan(7)));
        var exhausted = await Send(235, 19, DisassemblyBody(fragile.Id, 0, 14));
        Check.Equal("LocalExpertJobShopServed", exhausted.Outcome);
        var parsed5 = ParseAck(sent.First(frame => frame is { Class: 1, Opcode: 235 }));
        Check.Equal(490u, parsed5.Gold); Check.Equal(0, parsed5.Durability);
        Check.Equal(5, store.CommitCount);
        Check.True(!service.TryGetDisassembler(context, fragile.Id, out _));
        viewer.Frames.Clear();
        await service.TickAsync();
        var n526 = viewer.Frames.Where(frame => frame is { Class: 0, Opcode: 526 }).ToArray();
        Check.Equal(1, n526.Length);
        Check.Equal(fragile.Id, BinaryPrimitives.ReadUInt16LittleEndian(n526[0].Body));
        var noEntry = await Send(591, 20, new PacketWriter().U16(fragile.Id).Bytes());
        Check.Equal("LocalExpertJobShopRejected", noEntry.Outcome);
        CheckRejected(591, sent.Single());
        // Unknown owners still go through the real-peer rejection path.
        var unknown = await Send(235, 21, DisassemblyBody(60099, 0, 10));
        Check.Equal("LocalExpertJobShopRejected", unknown.Outcome);
        CheckRejected(235, sent.Single());
        Check.Equal(5, store.CommitCount);
        Check.True(File.Exists(service.ConfigPath));
        Check.True(service.List().All(row => row.Id is >= 60000 and <= 60999));
    }
}
