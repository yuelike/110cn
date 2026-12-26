using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>A read-only inspection snapshot of a currently visible fake actor.</summary>
public sealed record FakePlayerInspection(ushort Id, string Name, int Version, LocalCharacterView View);

/// <summary>Immutable copy of one fake disassembler's runtime quotation and machine state.</summary>
public sealed record FakeDisassemblerView(ushort Id, string Name, int Version, Guid ShopId, byte MachineLevel, uint Fee,
    ushort Durability, ushort X, ushort Y, int ChannelId, ushort Town, ushort Area);

public sealed partial class LocalFakePlayerService
{
    private ushort FullDurability(FakePlayerDefinition definition)
    {
        if (definition.Kind != "Disassembler") return 0;
        if (_expertJobs?.FindJob(3) is { } profession)
        {
            var repair = profession.Repairs.FirstOrDefault(row => row.Level == definition.MachineLevel);
            if (repair is not null && repair.MaximumDurability > 0) return repair.MaximumDurability;
            if (profession.InitialDurability > 0) return profession.InitialDurability;
        }
        return 200;
    }

    private static bool TryViewerScene(LocalPlayerConnectionView viewer, out ushort town, out ushort area)
    {
        town = 0;
        area = 0;
        if (!IsEligibleViewer(viewer) || !LocalPartyAuthority.Ready(viewer.Snapshot)
            || viewer.Snapshot.Get<LocalPlayerTradeState>() is { Active: true }
            || viewer.Account.Selected is null) return false;
        FakeViewerPlace(viewer.Snapshot, viewer.Account, out town, out area);
        return !LocalTownVisibility.PrivateRoom(town, area);
    }

    /// <summary>Effective current town area of a real viewer: live position when current, otherwise saved selection.</summary>
    internal static void FakeViewerPlace(SessionSnapshot snapshot, LocalAccountSnapshot account, out ushort town, out ushort area)
    {
        var selected = account.Selected!;
        town = selected.Town;
        area = selected.Area;
        if (snapshot.Get<LocalTownLivePosition>() is { } live && live.Matches(account, selected))
        {
            town = live.Town;
            area = live.Area;
        }
    }

    private LocalPlayerConnectionView? FindViewer(GameSession session)
        => _players.CurrentPlayers().FirstOrDefault(view => ReferenceEquals(view.Identity.Session, session));

    private HashSet<ushort> OccupiedIds()
        => _players.CurrentPlayers().Where(view => view.Identity.Uid != 0).Select(view => view.Identity.Uid).ToHashSet();

    /// <summary>Finds a visible fake by exact character name for C2147/C8 read-only inspection.</summary>
    public bool TryGetInspectionView(RouteContext viewerContext, string name, out FakePlayerInspection inspection)
    {
        inspection = null!;
        lock (_gate)
        {
            EnsureLoaded();
            if (!_globalEnabled) return false;
            if (!_fakes.Values.Any(row => row.Definition.Enabled
                && string.Equals(row.Definition.Name, name, StringComparison.OrdinalIgnoreCase))) return false;
        }
        var viewer = FindViewer(viewerContext.Session);
        if (viewer is null || viewerContext.ChannelId != viewer.Identity.ChannelId
            || !TryViewerScene(viewer, out ushort town, out ushort area)) return false;
        lock (_gate)
        {
            EnsureLoaded();
            if (!_globalEnabled) return false;
            var occupied = OccupiedIds();
            var fake = _fakes.Values.FirstOrDefault(row => row.Definition.Enabled
                && Matches(viewer, row.Definition, occupied, town, area)
                && string.Equals(row.Definition.Name, name, StringComparison.OrdinalIgnoreCase));
            if (fake is null) return false;
            var view = BuildView(fake.Definition, checked((byte)viewer.Identity.ChannelId), fake.CurrentX, fake.CurrentY, town, area);
            inspection = new FakePlayerInspection(fake.Definition.Id, fake.Definition.Name, fake.Version, view);
            return true;
        }
    }

    /// <summary>Finds a visible fake by its synthetic actor UID for the C8 mode3 character inspection.</summary>
    public bool TryGetInspectionView(RouteContext viewerContext, ushort id, out FakePlayerInspection inspection)
    {
        inspection = null!;
        var viewer = FindViewer(viewerContext.Session);
        if (viewer is null || viewerContext.ChannelId != viewer.Identity.ChannelId
            || !TryViewerScene(viewer, out ushort town, out ushort area)) return false;
        lock (_gate)
        {
            EnsureLoaded();
            if (!_globalEnabled || !_fakes.TryGetValue(id, out var fake)) return false;
            if (!fake.Definition.Enabled || !Matches(viewer, fake.Definition, OccupiedIds(), town, area)) return false;
            var view = BuildView(fake.Definition, checked((byte)viewer.Identity.ChannelId), fake.CurrentX, fake.CurrentY, town, area);
            inspection = new FakePlayerInspection(fake.Definition.Id, fake.Definition.Name, fake.Version, view);
            return true;
        }
    }

    /// <summary>Guard used after a read-only fake inspection projection: same actor version, scene and visibility.</summary>
    public bool IsInspectionVisible(RouteContext viewerContext, ushort id, int version)
    {
        var viewer = FindViewer(viewerContext.Session);
        if (viewer is null || viewerContext.ChannelId != viewer.Identity.ChannelId
            || !TryViewerScene(viewer, out ushort town, out ushort area)) return false;
        lock (_gate)
        {
            EnsureLoaded();
            if (!_globalEnabled || !_fakes.TryGetValue(id, out var fake) || fake.Version != version) return false;
            return fake.Definition.Enabled && Matches(viewer, fake.Definition, OccupiedIds(), town, area);
        }
    }

    /// <summary>Returns the fake actor version when it is currently a visible nearby-menu target, otherwise null.</summary>
    public int? FindNearbyFake(RouteContext viewerContext, ushort id)
    {
        var viewer = FindViewer(viewerContext.Session);
        if (viewer is null || viewerContext.ChannelId != viewer.Identity.ChannelId
            || !TryViewerScene(viewer, out ushort town, out ushort area)) return null;
        lock (_gate)
        {
            EnsureLoaded();
            if (!_globalEnabled || !_fakes.TryGetValue(id, out var fake)) return null;
            if (!fake.Definition.Enabled || !Matches(viewer, fake.Definition, OccupiedIds(), town, area)) return null;
            return fake.Version;
        }
    }

    public bool IsNearbyVisible(RouteContext viewerContext, ushort id, int version)
    {
        var viewer = FindViewer(viewerContext.Session);
        if (viewer is null || viewerContext.ChannelId != viewer.Identity.ChannelId
            || !TryViewerScene(viewer, out ushort town, out ushort area)) return false;
        lock (_gate)
        {
            EnsureLoaded();
            if (!_globalEnabled || !_fakes.TryGetValue(id, out var fake) || fake.Version != version) return false;
            return fake.Definition.Enabled && Matches(viewer, fake.Definition, OccupiedIds(), town, area);
        }
    }

    /// <summary>True when the id belongs to a configured disassembler fake (even if currently closed or disabled).</summary>
    public bool HasDisassembler(ushort id)
    {
        lock (_gate)
        {
            EnsureLoaded();
            return _fakes.TryGetValue(id, out var fake) && fake.Definition.Kind == "Disassembler";
        }
    }

    /// <summary>Authoritative current disassembler quotation visible to the real viewer session.</summary>
    public bool TryGetDisassembler(RouteContext viewerContext, ushort id, out FakeDisassemblerView info)
    {
        info = null!;
        var viewer = FindViewer(viewerContext.Session);
        if (viewer is null || viewerContext.ChannelId != viewer.Identity.ChannelId
            || !TryViewerScene(viewer, out ushort town, out ushort area)) return false;
        lock (_gate)
        {
            EnsureLoaded();
            if (!_globalEnabled || !_fakes.TryGetValue(id, out var fake)) return false;
            var definition = fake.Definition;
            if (!definition.Enabled || definition.Kind != "Disassembler" || !fake.ShopOpen || fake.Durability == 0) return false;
            if (!Matches(viewer, definition, OccupiedIds(), town, area)) return false;
            info = new FakeDisassemblerView(definition.Id, definition.Name, fake.Version, fake.ShopId, definition.MachineLevel,
                definition.Fee, fake.Durability, fake.CurrentX, fake.CurrentY, definition.ChannelId, definition.Town, definition.Area);
            return true;
        }
    }

    public SemaphoreSlim? GetDisassemblerGate(ushort id)
    {
        lock (_gate)
        {
            EnsureLoaded();
            return _fakes.TryGetValue(id, out var fake) && fake.Definition.Kind == "Disassembler" ? fake.Gate : null;
        }
    }

    /// <summary>Revalidates the exact runtime quotation under the owner gate immediately before COMMIT.</summary>
    public bool IsDisassemblerAvailable(RouteContext viewerContext, ushort id, int expectedVersion, Guid expectedShopId)
        => TryGetDisassembler(viewerContext, id, out var info)
            && info.Version == expectedVersion && info.ShopId == expectedShopId && info.Durability > 0;

    /// <summary>Consumes the table-defined durability of one already committed customer disassembly batch.</summary>
    public int? CommitDisassembly(ushort id, int expectedVersion, Guid expectedShopId, ushort loss)
    {
        lock (_gate)
        {
            EnsureLoaded();
            if (!_fakes.TryGetValue(id, out var fake) || fake.Definition.Kind != "Disassembler"
                || fake.Version != expectedVersion || fake.ShopId != expectedShopId
                || !fake.ShopOpen || fake.Durability < loss) return null;
            fake.Durability = (ushort)(fake.Durability - loss);
            if (fake.Durability == 0) fake.ShopOpen = false;
            _log?.LogInformation("FakePlayerDisassembled {Id} {Name} Loss={Loss} Durability={Durability}",
                id, fake.Definition.Name, loss, fake.Durability);
            return fake.Durability;
        }
    }
}
