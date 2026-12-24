using LibFopSLop.Rlv.Tests.Mocking;

namespace LibFopSLop.Rlv.Tests.Commands
{
    /// <summary>Forced wear skips what the wear locks forbid, whoever issued it, as the reference does.</summary>
    public class ForceWearLockTests : RestrictionsBase
    {
        private static readonly Guid OtherObject = new("22222222-2222-4222-8222-222222222222");

        private List<AttachmentRequest> _attached = [];

        private SampleInventoryTree Setup(params RlvInventoryItem[] external)
        {
            var sampleTree = SampleInventoryTree.BuildInventoryTree();
            sampleTree.Root_Clothing_HappyShirt.WearableType = RlvWearableType.Shirt;
            sampleTree.Root_Clothing_RetroPants.WearableType = RlvWearableType.Pants;

            var inventoryMap = new InventoryMap(sampleTree.Root, external);
            _queryCallbacks.Setup(e => e.TryGetInventoryMapAsync(default)).ReturnsAsync((true, inventoryMap));
            _actionCallbacks
                .Setup(e => e.AttachAsync(It.IsAny<IReadOnlyList<AttachmentRequest>>(), It.IsAny<CancellationToken>()))
                .Callback<IReadOnlyList<AttachmentRequest>, CancellationToken>((requests, _) => _attached = requests.ToList())
                .Returns(Task.CompletedTask);
            return sampleTree;
        }

        [Fact]
        public async Task AddOutfitForLayer_SkipsThatLayerOnly()
        {
            var sampleTree = Setup();
            await _rlv.ProcessMessage("@addoutfit:shirt=n", OtherObject, "Other");

            await _rlv.ProcessMessage("@attach:Clothing=force", _sender.Id, _sender.Name);

            Assert.DoesNotContain(_attached, n => n.ItemId == sampleTree.Root_Clothing_HappyShirt.Id);
            Assert.Contains(_attached, n => n.ItemId == sampleTree.Root_Clothing_RetroPants.Id);
            Assert.Contains(_attached, n => n.ItemId == sampleTree.Root_Clothing_BusinessPants_Pelvis.Id);
        }

        [Fact]
        public async Task AddAttachForPoint_SkipsObjectsForThatPoint()
        {
            var sampleTree = Setup();
            await _rlv.ProcessMessage("@addattach:chin=n", OtherObject, "Other");

            await _rlv.ProcessMessage("@attach:Clothing/Hats=force", _sender.Id, _sender.Name);

            var request = Assert.Single(_attached);
            Assert.Equal(sampleTree.Root_Clothing_Hats_PartyHat_Spine.Id, request.ItemId);
        }

        [Fact]
        public async Task IssuerOwnRestrictionsAlsoApply()
        {
            Setup();
            await _rlv.ProcessMessage("@addattach=n", _sender.Id, _sender.Name);

            await _rlv.ProcessMessage("@attach:Clothing/Hats=force", _sender.Id, _sender.Name);

            Assert.Empty(_attached);
        }

        [Fact]
        public async Task LockedFolder_IsSkipped()
        {
            var sampleTree = Setup();
            await _rlv.ProcessMessage("@attachthis:Clothing/Hats=n", OtherObject, "Other");

            await _rlv.ProcessMessage("@attachall:Clothing=force", _sender.Id, _sender.Name);

            Assert.DoesNotContain(_attached, n => n.ItemId == sampleTree.Root_Clothing_Hats_FancyHat_Chin.Id);
            Assert.DoesNotContain(_attached, n => n.ItemId == sampleTree.Root_Clothing_Hats_PartyHat_Spine.Id);
            Assert.Contains(_attached, n => n.ItemId == sampleTree.Root_Clothing_HappyShirt.Id);
        }

        [Fact]
        public async Task SharedWear_BlocksForcedWear()
        {
            Setup();
            await _rlv.ProcessMessage("@sharedwear=n", OtherObject, "Other");

            await _rlv.ProcessMessage("@attach:Clothing=force", _sender.Id, _sender.Name);

            Assert.Empty(_attached);
        }

        [Fact]
        public async Task Replace_SkippedWhenTheWornItemIsLocked_AddStillAllowed()
        {
            var wornShirt = new RlvInventoryItem(new Guid("99999999-0000-4000-8000-000000000001"), "Worn Shirt", false, new Guid("99999999-0000-4000-8000-0000000000ff"), null, null, RlvWearableType.Shirt, null);
            var sampleTree = Setup(wornShirt);
            await _rlv.ProcessMessage("@remoutfit:shirt=n", OtherObject, "Other");

            await _rlv.ProcessMessage("@attach:Clothing=force", _sender.Id, _sender.Name);
            Assert.DoesNotContain(_attached, n => n.ItemId == sampleTree.Root_Clothing_HappyShirt.Id);

            await _rlv.ProcessMessage("@attachover:Clothing=force", _sender.Id, _sender.Name);
            Assert.Contains(_attached, n => n.ItemId == sampleTree.Root_Clothing_HappyShirt.Id && n.ReplaceExistingAttachments == false);
        }

        [Fact]
        public async Task Replace_SkippedWhenTheAttachPointHoldsALockedAttachment()
        {
            var wornCollar = new RlvInventoryItem(new Guid("99999999-0000-4000-8000-000000000002"), "Collar", false, new Guid("99999999-0000-4000-8000-0000000000ff"), RlvAttachmentPoint.Chin, OtherObject, null, null);
            var sampleTree = Setup(wornCollar);
            await _rlv.ProcessMessage("@detach=n", OtherObject, "Other");

            await _rlv.ProcessMessage("@attach:Clothing/Hats=force", _sender.Id, _sender.Name);

            var request = Assert.Single(_attached);
            Assert.Equal(sampleTree.Root_Clothing_Hats_PartyHat_Spine.Id, request.ItemId);
        }

        [Fact]
        public async Task SecondItemOfOneLayer_IsAdded()
        {
            var sampleTree = Setup();
            sampleTree.Root_Clothing_BusinessPants_Pelvis.WearableType = RlvWearableType.Pants;

            await _rlv.ProcessMessage("@attach:Clothing=force", _sender.Id, _sender.Name);

            var pants = _attached.Where(n => n.ItemId == sampleTree.Root_Clothing_RetroPants.Id || n.ItemId == sampleTree.Root_Clothing_BusinessPants_Pelvis.Id).ToList();
            Assert.Equal(2, pants.Count);
            Assert.Single(pants, n => n.ReplaceExistingAttachments == true);
            Assert.Single(pants, n => n.ReplaceExistingAttachments == false);
        }
    }
}
