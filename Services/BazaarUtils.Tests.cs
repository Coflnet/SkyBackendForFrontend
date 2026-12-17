using Coflnet.Sky.Commands.Shared;
using NUnit.Framework;

namespace Coflnet.Sky.Commands;

public class BazaarUtilsTests
{
    [TestCase("ENCHANTMENT_BOBBIN_TIME_3", "Bobbin' Time III", "/recipe Bobbin' Time")]
    [TestCase("ENCHANTMENT_ULTIMATE_WISE_5", "Wise V", "/recipe Wise")]
    [TestCase("HYPER_CATALYST", "Hyper Catalyst", "/recipe Hyper Catalyst")]
    [TestCase("ENCHANTED_IRON", "Enchanted Iron", "/recipe Enchanted Iron")]
    public void RecipeCommandStripsEnchantmentLevel(string tag, string name, string expected)
    {
        Assert.That(BazaarUtils.RecipeCommand(tag, name), Is.EqualTo(expected));
    }

    [TestCase("ENCHANTMENT_LOOTING_NEW_6", "Looting VI")]
    [TestCase("ENCHANTMENT_LOOTING_NEW_7", "Looting VII")]
    public void LootingBooksUseTheMenuName(string tag, string expected)
    {
        Assert.That(BazaarUtils.GetSearchValue(tag, "Enchanted Book"), Is.EqualTo(expected));
    }

    [Test]
    public void EnchantmentBookTagIsConvertedToFullEnchantmentName()
    {
        var result = BazaarUtils.GetSearchValue("ENCHANTMENT_TURBO_PUMPKIN_5", "Enchanted Book");

        Assert.That(result, Is.EqualTo("Turbo-Pumpkin V"));
    }
}
