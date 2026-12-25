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
    }

    private sealed record Publish(LocalAccountSnapshot Account, LocalChannelState Channel) : SessionCommand;
    private sealed record Published(LocalAccountSnapshot Account, LocalChannelState Channel) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Channel];
    }
    private sealed class Executor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            var seed = (Publish)command;
            return ValueTask.FromResult(new CommandEffect("FakeFixture", new Published(seed.Account, seed.Channel)));
        }
    }
    private sealed class Viewer : IAsyncDisposable
    {
        public GameSession Session { get; } = new(16, new Executor());
        public List<WirePacket> Frames { get; } = [];
        public LocalPlayerConnectionBinding? Binding { get; set; }
        public LocalAccountSnapshot Account { get; private set; } = null!;
        public LocalChannelState Channel { get; private set; } = null!;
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
        public Task PublishAsync() => Session.SubmitAsync(new Publish(Account, Channel));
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
}
