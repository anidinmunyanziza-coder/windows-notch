using System.Linq;
using Atoll.UI.Settings;
using Xunit;

namespace Atoll.UnitTests;

public class SettingsCatalogTests
{
    private static readonly SettingItem[] All =
        SettingsCatalog.Pages.SelectMany(p => p.Groups).SelectMany(g => g.Items).ToArray();

    [Fact]
    public void EveryKeyAppearsOnce()
    {
        Assert.Empty(All.GroupBy(i => i.Key).Where(g => g.Count() > 1).Select(g => g.Key));
    }

    [Fact]
    public void DependenciesPointAtToggles()
    {
        foreach (var item in All.Where(i => i.DependsOn is not null))
            Assert.Contains(All, p => p.Key == item.DependsOn && p.Kind == SettingKind.Toggle);
    }

    [Fact]
    public void DefaultsMatchTheirKind()
    {
        foreach (var item in All)
        {
            switch (item.Kind)
            {
                case SettingKind.Toggle: Assert.IsType<bool>(item.Default); break;
                case SettingKind.Slider:
                    var d = System.Convert.ToDouble(item.Default);
                    Assert.InRange(d, item.Min, item.Max);
                    break;
                case SettingKind.Choice:
                    Assert.Contains(item.Options!, o => o.Value == (string)item.Default);
                    break;
                default: Assert.IsType<string>(item.Default); break;
            }
        }
    }
}
