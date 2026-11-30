using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed class LegacyTaskInventoryTests
    {
        private static readonly Guid s_object = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        private static readonly Guid s_agent = Guid.Parse("11111111-2222-3333-4444-555555555555");
        private static readonly Guid s_asset = Guid.Parse("66666666-7777-8888-9999-aaaaaaaaaaaa");

        [Fact]
        public void LegacyStreamParsesItemsPermissionsSaleAndDescription()
        {
            var text = $$"""
                	inv_object	0
                	{
                		obj_id	00000000-0000-0000-0000-000000000000
                		parent_id	00000000-0000-0000-0000-000000000000
                		type	category
                		name	Contents|
                	}
                	inv_item	0
                	{
                		item_id	12340000-0000-0000-0000-000000000001
                		parent_id	{{s_object:D}}
                		permissions 0
                		{
                			base_mask	0008e000
                			owner_mask	0008e000
                			group_mask	00008000
                			everyone_mask	00002000
                			next_owner_mask	0000a000
                			creator_id	{{s_agent:D}}
                			owner_id	{{s_agent:D}}
                			last_owner_id	00000000-0000-0000-0000-000000000000
                			group_id	00000000-0000-0000-0000-000000000000
                		}
                		asset_id	{{s_asset:D}}
                		type	lsltext
                		inv_type	script
                		flags	00000011
                		sale_info 0
                		{
                			sale_type	copy
                			sale_price	7
                		}
                		name	My Script|
                		desc	Line one\nLine two|
                		creation_date	1700000000
                	}
                """;

            var snapshot = LegacyTaskInventory.Parse(text, s_object, 3);

            Assert.Equal(3, snapshot.Serial);
            var item = Assert.Single(snapshot.Items);
            Assert.Equal(("My Script", "Line one\nLine two"), (item.Details.Item.Name, item.Details.Item.Description));
            Assert.Equal((10, 10), (item.Details.Item.AssetType, item.Details.Item.InventoryType));
            Assert.Equal(s_asset, item.Details.AssetId);
            Assert.Equal(s_agent, item.Details.OwnerId);
            Assert.Equal((1u << 19) | (1u << 15) | (1u << 14) | (1u << 13), item.Details.BaseMask);
            Assert.Equal((uint)(1u << 15), item.Details.GroupMask);
            Assert.Equal((uint)(1u << 13), item.Details.EveryoneMask);
            Assert.Equal((uint)((1u << 15) | (1u << 13)), item.Details.NextOwnerMask);
            Assert.Equal(17, item.Details.Item.Flags);
            Assert.Equal("copy", item.Details.SaleType);
            Assert.Equal(7, item.Details.SalePrice);
            Assert.Equal(1700000000, item.Details.CreatedAt!.Value.ToUnixTimeSeconds());
            Assert.Null(item.Running);
        }

        [Fact]
        public void LegacyStreamDecodesShadowAssetsAndLegacyCreatorMask()
        {
            var shadowMask = Guid.Parse("3c115e51-04f4-523c-9fa6-98aff1034730");
            var original = s_asset.ToByteArray(bigEndian: true);
            var mask = shadowMask.ToByteArray(bigEndian: true);
            for (var index = 0; index < original.Length; index++)
            {
                original[index] ^= mask[index];
            }
            var shadow = new Guid(original, bigEndian: true);
            var text = $$"""
                	inv_item	0
                	{
                		item_id	12340000-0000-0000-0000-000000000002
                		parent_id	{{s_object:D}}
                		permissions 0
                		{
                			creator_mask	00002000
                			owner_mask	00002000
                			next_owner_mask	00000000
                			creator_id	{{s_agent:D}}
                			owner_id	{{s_agent:D}}
                		}
                		shadow_id	{{shadow:D}}
                		type	texture
                		inv_type	texture
                		flags	0
                		sale_info 0
                		{
                			sale_type	not
                			sale_price	0
                		}
                		name	Texture|
                		desc	|
                		creation_date	1
                	}
                """;

            var item = Assert.Single(LegacyTaskInventory.Parse(text, s_object, 1).Items);

            Assert.Equal(s_asset, item.Details.AssetId);
            Assert.Equal((uint)((1u << 19) | (1u << 13)), item.Details.BaseMask);
            Assert.Equal(0u, item.Details.NextOwnerMask);
        }

        [Fact]
        public void LegacyStreamHandlesUnterminatedDescriptionAndUnrestrictedTypes()
        {
            var text = $$"""
                	inv_item	0
                	{
                		item_id	12340000-0000-0000-0000-000000000003
                		parent_id	{{s_object:D}}
                		permissions 0
                		{
                			base_mask	00002000
                			owner_mask	00002000
                			next_owner_mask	00002000
                			creator_id	{{s_agent:D}}
                			owner_id	{{s_agent:D}}
                		}
                		asset_id	{{s_asset:D}}
                		type	callcard
                		inv_type	callcard
                		flags	0
                		sale_info 0
                		{
                			sale_type	not
                			sale_price	0
                		}
                		name	Card|
                		desc	first line
                		second line|
                		creation_date	1
                	}
                """;

            var item = Assert.Single(LegacyTaskInventory.Parse(text, s_object, 1).Items);

            Assert.Equal("first line\n\t\tsecond line", item.Details.Item.Description);
            Assert.Equal(0x7FFFFFFFu, item.Details.BaseMask);
            Assert.Equal(0x7FFFFFFFu, item.Details.NextOwnerMask);
        }

        [Fact]
        public void LegacyStreamRejectsRowsForAnotherObject()
        {
            var text = $$"""
                	inv_item	0
                	{
                		item_id	12340000-0000-0000-0000-000000000004
                		parent_id	99999999-0000-0000-0000-000000000000
                		permissions 0
                		{
                			base_mask	0
                		}
                		type	texture
                		name	Wrong|
                		desc	|
                	}
                """;

            Assert.Throws<FormatException>(() => LegacyTaskInventory.Parse(text, s_object, 1));
        }
    }
}
