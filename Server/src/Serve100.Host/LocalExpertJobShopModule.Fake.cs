using System.Collections.Immutable;
using System.Security.Cryptography;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalExpertJobShopModule
{
    /// <summary>Real customer transaction against an in-memory fake disassembler stall. The fake owns no account or save row.</summary>
    private async ValueTask<RouteResult> FakeDisassemblyAsync(WirePacket packet,RouteContext context,ushort owner,
        LocalFakePlayerService fakePlayers,CancellationToken token)
    {
        Require(packet.Opcode==235,"Fake disassembler only supports ordinary disassembly");
        var assets=FakeAssets??throw new Rejected("Profession inventory store is unavailable");
        var dto=LocalExpertJobPackets.ReadDisassembly(packet.Body);
        ArgumentNullException.ThrowIfNull(fakePlayers);
        Require(dto.Owner==owner&&dto.List==0,"Profession disassembly requires ordinary inventory");
        Require(dto.Slots.Length is >0 and <=56,"Profession disassembly requires at least one source");
        var gate=fakePlayers.GetDisassemblerGate(owner)??throw new Rejected("Profession stall owner is not uniquely available in this area");
        await gate.WaitAsync(token);
        try
        {
            // Reserve the customer's single session owner for the whole durable read, plan,
            // prepare and commit. This is the same ownership model as the real shop service:
            // movement/position saves cannot publish a new revision between planning and commit.
            await using var owners=await LocalSocialOwners.AcquireAsync([context],token);
            var reserved=owners.Snapshot(context);
            Require(Eligible(context,reserved),"Profession service requires a living town owner");
            var account=Account(reserved);
            Require(LocalEntryRules.Owns(account,context.Session.Id)&&account.Selected is not null,"Profession service requires the current owner");
            Require(fakePlayers.TryGetDisassembler(context,owner,out var fake),"Profession service stall is unavailable");
            Require(fake.ChannelId==context.ChannelId,"Profession stall owner is not uniquely available in this area");
            var selected=account.Selected!;
            LocalFakePlayerService.FakeViewerPlace(reserved,account,out ushort viewerTown,out ushort viewerArea);
            var visit=reserved.Get<LocalFakeDisassemblerVisit>();
            Require(visit is {Active:true}&&visit.Owner==context.Session.Id&&visit.Epoch==account.Epoch
                &&visit.Character==selected.Id&&visit.Keeper==owner&&visit.FakeVersion==fake.Version
                &&visit.ShopId==fake.ShopId&&visit.Fee==fake.Fee&&visit.ChannelId==context.ChannelId
                &&visit.Town==viewerTown&&visit.Area==viewerArea,
                "Profession service requires the current quoted stall");
            // Movement/position saves advance the character revision without touching the published
            // LocalAssetsSnapshot. Always read durable committed inventory; a cached snapshot is only
            // a read hint when its revision is still current for this account.
            var cached=reserved.Get<LocalAssetsSnapshot>();
            var before=await assets.ReadAssetsAsync(account,cached?.Current(account)==true?cached:null,token);
            LocalAssetsRules.Validate(before,account);
            var definition=fake.MachineLevel is >=1 and <=11
                ?new LocalExpertJobState(3,Math.Max((byte)1,fake.MachineLevel),0,fake.Durability,ImmutableHashSet<uint>.Empty){MachineLevel=fake.MachineLevel}
                :throw new InvalidDataException("Fake disassembler machine level is invalid");
            LocalExpertJobRules.Validate(definition);
            long fee=checked((long)fake.Fee*dto.Slots.Length);
            if(fee>int.MaxValue)throw new InvalidDataException("Expert shop batch fee exceeds its signed native range");
            long now=Now;
            if(now<0)throw new InvalidDataException("Profession service clock is invalid");
            var at=DateTimeOffset.FromUnixTimeSeconds(now);
            PrepareDisassembly?.Invoke(LocalItemRules.All(before).Where(row=>row.Location==0&&dto.Slots.Contains(row.Slot)).Select(row=>row.Template.TemplateId));
            var random=new Random(RandomNumberGenerator.GetInt32(int.MaxValue));
            var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
            var products=new Dictionary<uint,uint>();
            var buyerProfile=selected.Gameplay;
            ushort loss=0;
            var state=definition;
            foreach(ushort slot in dto.Slots)
            {
                var operation=LocalExpertJobDisassemblyOperations.Plan(before,state,(short)slot,catalog,commerce,random,now,selfService:false);
                if(operation.Debit.Expected is not {} source)throw new InvalidDataException("Disassembly source is absent");
                debits.Add(operation.Debit);
                buyerProfile=LocalCustomOptionCollectionRules.CollectFromCustomEquipment(buyerProfile,source,Growth110);
                foreach(var material in operation.Products)
                    products[material.ItemId]=checked(products.GetValueOrDefault(material.ItemId)+material.Count);
                loss=checked((ushort)(loss+operation.DurabilityLoss));
                state=state with {Durability=checked((ushort)(state.Durability-operation.DurabilityLoss))};
            }
            var grants=new List<LocalAssetGrant>();
            foreach(var product in products.OrderBy(pair=>pair.Key))
            {
                var template=templates.Get(product.Key)??Growth110?.PrepareStackableTemplate(product.Key)
                    ??throw new InvalidDataException("Expert shop output template is unavailable");
                if(template.TemplateId!=product.Key||template.AccountCommonInventory||LocalItemRules.BagLocation(template)!=0)
                    throw new InvalidDataException("Expert shop output must use ordinary inventory");
                grants.Add(LocalGiftBoxRules.Grant(template,product.Value,at));
            }
            var buyerNext=ReferenceEquals(buyerProfile,selected.Gameplay)?selected:selected with {Gameplay=buyerProfile};
            var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),grants.ToImmutableArray(),new(Gold:-fee),
                receipt:null,nextCharacter:buyerNext,preferQuickSlots:true,debitTime:at);
            var scene=LocalChannelTownScene.CaptureTown(reserved,context.Session.Id,account);
            using var write=await assets.PrepareInventoryChangeAsync(account,before,buyerNext,next,LocalInventoryAction.Disassemble,scene,token);
            var proposedAccount=write.ProposedAccount;
            var proposedAssets=write.ProposedAssets;
            LocalAssetsRules.Validate(proposedAssets,proposedAccount);
            Require(proposedAssets.Gold==before.Gold-fee&&proposedAssets.Revision==before.Revision+1,
                "Profession service prepared inventory differs from its frozen debit");
            var actualGrants=LocalAssetMutations.Granted(before,proposedAssets)
                .Select(row=>(row.Slot,row.TemplateId,row.Granted)).ToArray();
            var buyerProjection=Projection(context,new LocalSocialParticipant(proposedAccount,proposedAssets),before,packet.Sequence).ToArray();
            var customNotice=context.Client110Bridge
                &&LocalCustomOptionCollectionRules.HasChanged(selected.Gameplay,proposedAccount.Selected?.Gameplay)
                ?Frame(Client110GrowthPackets.CustomOptionCollectionNoticeOpcode,
                    Client110GrowthPackets.CustomOptionCollectionNotice(
                        LocalCustomOptionCollectionRules.ToNoticeGroups(proposedAccount.Selected?.Gameplay)),packet.Sequence)
                :null;
            Require(Eligible(context,reserved)&&reserved.Get<LocalFakeDisassemblerVisit>() is {Active:true} latest
                &&latest.FakeVersion==fake.Version&&latest.ShopId==fake.ShopId&&fakePlayers.IsDisassemblerAvailable(context,owner,fake.Version,fake.ShopId),
                "Profession service location changed before commit");
            var effects=new Dictionary<GameSession,CommandEffect>{{context.Session,Effect("Served",proposedAccount,proposedAssets)}};
            var committed=owners.TryCommit(effects,()=>
            {
                try {write.Commit();return true;}
                catch(LocalEntryPersistenceException){return false;}
            },token);
            Require(committed is not null,"Profession service transaction rolled back");
            await owners.ReleaseReservationsAsync();
            // The customer's assets already committed; a concurrent GM reset must not turn the committed
            // service into a rejection. In that rare case report the frozen post-plan durability.
            int remaining=fakePlayers.CommitDisassembly(owner,fake.Version,fake.ShopId,loss)??state.Durability;
            byte[] ack=LocalExpertJobPackets.Disassembled(0,owner,dto.Slots,actualGrants,checked((uint)proposedAssets.Gold),remaining);
            var buyerFrames=new List<byte[]>{Frame(packet.Opcode,ack,packet.Sequence,1)};
            buyerFrames.AddRange(buyerProjection);
            if(customNotice is not null)buyerFrames.Add(customNotice);
            await LocalSocialDelivery.SendFramesAsync(context,buyerFrames,CancellationToken.None);
            await context.RecordResultAsync("LocalExpertJobShopServed",$"opcode={packet.Opcode}; owner={owner}; fee={fee}; durability={remaining}; fake=true; UI=NOT_OBSERVED");
            return new("LocalExpertJobShopServed");
        }
        finally { gate.Release(); }
    }
}
