using Pharmacy.Core.Inventory;
using Xunit;

namespace Pharmacy.Tests;

public sealed class PackagingCompositeTests
{
    private static readonly (string, int)[] Ladder = [("حبة", 1), ("باكت", 20), ("كرتون", 100)];

    [Fact]
    public void CompositeToBase_SumsEveryPart()
    {
        Assert.Equal(2 * 100 + 3 * 20 + 5, PackagingUnitRules.CompositeToBase([(2, 100), (3, 20), (5, 1)]));
        Assert.Equal(0, PackagingUnitRules.CompositeToBase([]));
        Assert.Equal(0, PackagingUnitRules.CompositeToBase([(0, 100), (0, 20), (0, 1)]));
        Assert.Equal(7, PackagingUnitRules.CompositeToBase([(7, 1)]));
    }

    [Fact]
    public void CompositeToBase_RejectsNegativeInvalidFactorAndOverflow()
    {
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.CompositeToBase([(1, 20), (-1, 1)]));
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.CompositeToBase([(1, 0)]));
        // Each part fits, the total does not.
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.CompositeToBase([(int.MaxValue, 1), (1, 1)]));
        // A single part overflows on its own.
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.CompositeToBase([(int.MaxValue / 2 + 1, 2)]));
        Assert.Throws<ArgumentNullException>(() => PackagingUnitRules.CompositeToBase(null!));
    }

    [Fact]
    public void Decompose_UsesLargestUnitsFirst_AndKeepsTheRestInPills()
    {
        var parts = PackagingUnitRules.Decompose(265, Ladder);
        Assert.Equal([("كرتون", 100, 2), ("باكت", 20, 3), ("حبة", 1, 5)], parts.Select(p => (p.UnitNameAr, p.FactorToBase, p.Quantity)));
        Assert.Equal("2 كرتون + 3 باكت + 5 حبة", PackagingUnitRules.FormatComposite(parts));

        // Round trip: the parts convert back to the same base quantity.
        Assert.Equal(265, PackagingUnitRules.CompositeToBase(parts.Select(p => (p.Quantity, p.FactorToBase))));
    }

    [Fact]
    public void Decompose_EdgeCases()
    {
        Assert.Equal("0 حبة", PackagingUnitRules.FormatComposite(PackagingUnitRules.Decompose(0, Ladder)));
        Assert.Equal("1 كرتون", PackagingUnitRules.FormatComposite(PackagingUnitRules.Decompose(100, Ladder)));
        Assert.Equal("4 باكت + 19 حبة", PackagingUnitRules.FormatComposite(PackagingUnitRules.Decompose(99, Ladder)));
        Assert.Equal("7 حبة", PackagingUnitRules.FormatComposite(PackagingUnitRules.Decompose(7, Ladder)));
        // Only the base unit, or no units at all.
        Assert.Equal("150 حبة", PackagingUnitRules.FormatComposite(PackagingUnitRules.Decompose(150, [("حبة", 1)])));
        Assert.Equal("150 حبة", PackagingUnitRules.FormatComposite(PackagingUnitRules.Decompose(150, [])));
        // Input order does not matter; a duplicate factor keeps the first name; blanks are ignored.
        Assert.Equal("1 علبة + 1 شريط",
            PackagingUnitRules.FormatComposite(PackagingUnitRules.Decompose(40, [("شريط", 10), ("", 5), ("علبة", 30), ("صندوق", 30)])));
        // Factors that do not divide each other still convert back exactly.
        var odd = PackagingUnitRules.Decompose(100, [("علبة", 30), ("شريط", 7)]);
        Assert.Equal("3 علبة + 1 شريط + 3 حبة", PackagingUnitRules.FormatComposite(odd));
        Assert.Equal(100, PackagingUnitRules.CompositeToBase(odd.Select(p => (p.Quantity, p.FactorToBase))));

        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.Decompose(-1, Ladder));
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.Decompose(10, [("باكت", 0)]));
    }

    [Fact]
    public void ResolveNestedFactors_ConvertsChainsToDirectPillFactors()
    {
        var resolved = PackagingUnitRules.ResolveNestedFactors([
            new NestedUnitDefinition("كرتون", 5, "باكت"),
            new NestedUnitDefinition("باكت", 20, "حبة"),
            new NestedUnitDefinition("شريط", 10, null)
        ]);
        Assert.Equal([("كرتون", 100), ("باكت", 20), ("شريط", 10)], resolved);

        // Three levels, names trimmed.
        var deep = PackagingUnitRules.ResolveNestedFactors([
            new NestedUnitDefinition(" صندوق ", 4, "كرتون"),
            new NestedUnitDefinition("كرتون", 5, " باكت"),
            new NestedUnitDefinition("باكت", 2, "شريط"),
            new NestedUnitDefinition("شريط", 10, "حبة")
        ]);
        Assert.Equal([("صندوق", 400), ("كرتون", 100), ("باكت", 20), ("شريط", 10)], deep);
        Assert.Empty(PackagingUnitRules.ResolveNestedFactors([]));
    }

    [Fact]
    public void ResolveNestedFactors_RejectsInvalidDefinitions()
    {
        void Rejects(params NestedUnitDefinition[] defs) =>
            Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.ResolveNestedFactors(defs));

        Rejects(new NestedUnitDefinition("", 5, "حبة"));
        Rejects(new NestedUnitDefinition("حبة", 2, null));
        Rejects(new NestedUnitDefinition("باكت", 0, "حبة"));
        Rejects(new NestedUnitDefinition("باكت", 10, "حبة"), new NestedUnitDefinition("باكت", 20, "حبة"));
        Rejects(new NestedUnitDefinition("باكت", 10, "باكت"));
        Rejects(new NestedUnitDefinition("كرتون", 5, "علبة"));
        Rejects(new NestedUnitDefinition("أ", 2, "ب"), new NestedUnitDefinition("ب", 3, "أ"));
        Rejects(new NestedUnitDefinition("كبير", int.MaxValue, "صغير"), new NestedUnitDefinition("صغير", 2, "حبة"));
    }

    [Fact]
    public void ToNestedDefinitions_ExpressesUnitsThroughTheLargestExactContainer()
    {
        var nested = PackagingUnitRules.ToNestedDefinitions([("حبة", 1), ("باكت", 20), ("كرتون", 100), ("علبة", 30)]);
        Assert.Equal([
            new NestedUnitDefinition("باكت", 20, "حبة"),
            new NestedUnitDefinition("كرتون", 5, "باكت"),
            new NestedUnitDefinition("علبة", 30, "حبة")
        ], nested);

        // Resolving the editing form gives the stored factors back.
        Assert.Equal([("باكت", 20), ("كرتون", 100), ("علبة", 30)], PackagingUnitRules.ResolveNestedFactors(nested));
    }

    [Fact]
    public void PackOnlyMedicine_UsesThePackAsBase_WithoutShowingTheInternalPill()
    {
        // Stored: حبة = 1 (internal), باكت = 1 (display base), كرتون = 10.
        (string, int)[] stored = [("حبة", 1), ("باكت", 1), ("كرتون", 10)];
        Assert.Equal("باكت", PackagingUnitRules.BaseDisplayName(stored));
        Assert.Equal("حبة", PackagingUnitRules.BaseDisplayName(Ladder));

        var resolved = PackagingUnitRules.ResolveNestedFactors([new NestedUnitDefinition("كرتون", 10, "باكت")], "باكت");
        Assert.Equal([("كرتون", 10)], resolved);
        PackagingUnitRules.ResolveNestedFactors([new NestedUnitDefinition("كرتون", 10, null)], "باكت");
        Assert.ThrowsAny<ArgumentException>(() =>
            PackagingUnitRules.ResolveNestedFactors([new NestedUnitDefinition("باكت", 10, "حبة")], "باكت"));

        Assert.Equal([new NestedUnitDefinition("كرتون", 10, "باكت")], PackagingUnitRules.ToNestedDefinitions(stored));
        Assert.Equal("3 كرتون + 4 باكت",
            PackagingUnitRules.FormatComposite(PackagingUnitRules.Decompose(34, stored, "باكت")));

        var selectable = PackagingUnitRules.SelectableUnits(
            stored.Select(u => new Pharmacy.Core.Entities.MedicineUnit { UnitNameAr = u.Item1, FactorToBase = u.Item2 }));
        Assert.Equal(["باكت", "كرتون"], selectable.Select(u => u.UnitNameAr));
        Assert.Equal(["حبة", "باكت", "كرتون"], PackagingUnitRules.SelectableUnits(
            Ladder.Select(u => new Pharmacy.Core.Entities.MedicineUnit { UnitNameAr = u.Item1, FactorToBase = u.Item2 }))
            .Select(u => u.UnitNameAr));
    }
}
