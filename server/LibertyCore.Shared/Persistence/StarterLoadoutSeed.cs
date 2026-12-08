namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Verified tutorial starter weapons, armor, consumables, and learned skill/variant loadout
/// extracted from captures/tcp_10000-11000-11003_live_20261205_231357.pcapng (0x12347F79 #35/#37/#177, 0x1234683A, 0x1234687A, 0x12346878).
/// </summary>
public static class StarterLoadoutSeed
{
    public readonly record struct EquipmentSeed(int EquipSlot, int ItemSlotIndex, int ItemTemplateId);
    public readonly record struct SkillSeed(int SkillId, int SkillLevel, int EquippedVariantId, int SlotIndex, int Flags);
    public readonly record struct SkillVariantSeed(int SkillId, int[] VariantIds);

    public const int StarterPotionTemplateId = 30200004;
    public const int StarterPotionQuantity = 100;
    public const int StarterPotionBagSlot = 1;

    /// <summary>
    /// Starter weapons (20084002 slot 7/0, 20024002 slot 8/2) and starter armor (slots 11..14).
    /// </summary>
    public static readonly IReadOnlyList<EquipmentSeed> StarterEquipment =
    [
        new(7, 0, 20084002),
        new(8, 2, 20024002),
        new(11, 8, 21244002),
        new(12, 10, 21484002),
        new(13, 12, 21264002),
        new(14, 14, 21304002)
    ];

    /// <summary>
    /// Verified 61 starter skills from 0x1234687A + 0x12346878 active hotbar variants.
    /// </summary>
    public static readonly IReadOnlyList<SkillSeed> StarterSkills =
    [
        new(1897506892, 0, 1895908316, 1, 0),
        new(1926432504, 20, 1936926228, 10, 0),
        new(1897769536, 20, 1912351328, 2, 0),
        new(1898294348, 20, 1911937964, 3, 0),
        new(1898032096, 10, 1911735536, 4, 0),
        new(1898819232, 10, 1934119240, 5, 0),
        new(1895118858, 0, 1, -1, 0),
        new(1926003110, 20, 1, -1, 0),
        new(1895119842, 20, 1924544902, 6, 6),
        new(1894858088, 20, 1927947934, 7, 6),
        new(1894071908, 20, 1929163952, 8, 6),
        new(1891454478, 10, 1891348088, 9, 6),
        new(1895121342, 0, 1, -1, 0),
        new(1926919784, 20, 1, -1, 0),
        new(1894699572, 50, 1, -1, 0),
        new(1895387684, 20, 1, -1, 0),
        new(1895647586, 20, 1, -1, 0),
        new(1927871100, 0, 1, -1, 0),
        new(1895086822, 0, 1, -1, 0),
        new(1895887488, 0, 1, -1, 0),
        new(1924210320, 20, 1, -1, 0),
        new(1896555636, 50, 1, -1, 0),
        new(1895872814, 10, 1, -1, 0),
        new(1936879584, 20, 1, -1, 0),
        new(1895900240, 20, 1, -1, 0),
        new(1902793522, 0, 1, -1, 0),
        new(1925347310, 20, 1, -1, 0),
        new(1902778520, 20, 1, -1, 0),
        new(1929369288, 20, 1, -1, 0),
        new(1902775722, 20, 1, -1, 0),
        new(1927666764, 10, 1, -1, 0),
        new(1896456702, 0, 1, -1, 0),
        new(1926960256, 20, 1, -1, 0),
        new(1896981984, 20, 1, -1, 0),
        new(1942695160, 20, 1, -1, 0),
        new(1895931166, 20, 1, -1, 0),
        new(1897244294, 10, 1, -1, 0),
        new(1895130772, 0, 1, -1, 0),
        new(1926395150, 20, 1, -1, 0),
        new(1895144136, 20, 1, -1, 0),
        new(1895131976, 10, 1, -1, 0),
        new(1895131524, 20, 1, -1, 0),
        new(1895130684, 10, 1, -1, 0),
        new(1928508010, 0, 1, -1, 0),
        new(1959923632, 0, 1, -1, 0),
        new(1961149528, 0, 1, -1, 0),
        new(1960972114, 0, 1, -1, 0),
        new(1961234260, 0, 1, -1, 0),
        new(1961496406, 0, 1, -1, 0),
        new(1928598454, 0, 1, -1, 0),
        new(1926644064, 20, 1, -1, 0),
        new(1900612204, 20, 1, -1, 0),
        new(1900658508, 20, 1, -1, 0),
        new(1925464934, 20, 1, -1, 0),
        new(1900654886, 20, 1, -1, 0),
        new(1881650602, 0, 1, -1, 0),
        new(1881520210, 0, 1, -1, 0),
        new(1882048432, 0, 1, -1, 0),
        new(1882312340, 0, 1, -1, 0),
        new(1882574540, 0, 1, -1, 0),
        new(1883099812, 0, 1, -1, 0)
    ];

    public static readonly IReadOnlyList<SkillVariantSeed> StarterSkillVariants =
    [
        new(1898294348, [1897769536, 1898032096, 1898819232, 1934169192, 1934431384]),
        new(1894858088, [1891454478, 1895119842, 0, 0, 0]),
        new(1895647586, [1894699572, 1895387684, 1894699572, 1927871100, 0]),
        new(1897244294, [1895882612, 1943631062, 1896981984, 0, 0]),
        new(1942695160, [1895882612, 1943631062, 1896981984, 0, 0]),
        new(1895151732, [1895144136, 1935297416, 1895130684, 0, 0]),
        new(1895131976, [1937504470, 1895144136, 1895130684, 0, 0]),
        new(1896555636, [1895872814, 1936977126, 1937728202, 1895900240, 1897080036]),
        new(1903040670, [1902778520, 1928813294, 1902909596, 1902778520, 1929369288]),
        new(1925464934, [1900658508, 1900612204, 1928086290, 1928603020, 1928661814]),
        new(1961149528, [1960972114, 1961758552, 1959137124, 0, 0]),
        new(1882312340, [1882048432, 1879694498, 1882836778, 1880743888, 0])
    ];

    public static readonly uint[] ActiveSkillGroupIds = [1892551964u, 1895097846u, 1894966882u];
}
