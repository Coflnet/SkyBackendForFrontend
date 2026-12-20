using Newtonsoft.Json;
using NUnit.Framework;

namespace Coflnet.Sky.Commands.Shared;

public class ProfileClientTests
{
    [Test]
    public void ReadsProfileWithOmittedRequiredFields()
    {
        var member = ProfileClient.DeserializeProfile("""
            {
                "currencies": { "coin_purse": 123 },
                "pets_data": { "pets": [{ "type": "SHEEP", "exp": 456, "active": true, "candyUsed": 0 }] },
                "inventory": { "bag_contents": { "talisman_bag": { "data": "AQID" }, "sacks_bag": { "data": "sacks" } } },
                "shards": { "owned": [{ "type": "PEST", "amount_owned": 3 }] },
                "shared_inventory": { "carnival_mask_inventory_contents": { "data": "masks" } },
                "loadout": { "armor": { "1": { "HELMET": { "data": "helmet" } }, "equipped_set": 2 } }
            }
            """);

        Assert.That(member.Currencies.CoinPurse, Is.EqualTo(123));
        Assert.That(member.Currencies.MotesPurse, Is.Zero);
        Assert.That(member.PetsData.Pets[0].Exp, Is.EqualTo(456));
        Assert.That(member.PetsData.Pets[0].TotalExpGained, Is.Zero);
        Assert.That(member.Inventory.BagContents.TalismanBag.Data, Is.EqualTo("AQID"));
        Assert.That(member.Inventory.BagContents.SacksBag.Data, Is.EqualTo("sacks"));
        Assert.That(member.Shards.Owned[0].AmountOwned, Is.EqualTo(3));
        Assert.That(member.SharedInventory.CarnivalMaskInventoryContents.Data, Is.EqualTo("masks"));
        Assert.That(member.Loadout.Armor.Keys, Is.EquivalentTo(new[] { "1", "equipped_set" }));
    }

    [TestCase("{\"currencies\":{\"motes_purse\":{}}}")]
    [TestCase("{\"currencies\":{\"motes_purse\":null}}")]
    public void RejectsInvalidValuesInPresentFields(string json)
    {
        Assert.That(() => ProfileClient.DeserializeProfile(json), Throws.InstanceOf<JsonException>().With.Message.Contains("motes_purse"));
    }
}
