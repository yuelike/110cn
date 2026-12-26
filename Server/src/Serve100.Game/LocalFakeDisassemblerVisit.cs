namespace Serve100.Game;

// Per-connection quotation for a synthetic disassembler stall. Re-entering, GM resets,
// closing the window or the machine reaching zero durability invalidates old quotations.
public sealed record LocalFakeDisassemblerVisit(Guid Owner, long Epoch, ushort Character, ushort Keeper, int FakeVersion,
    Guid ShopId, uint Fee, int ChannelId, ushort Town, ushort Area, bool Active = true) : IModuleState;
