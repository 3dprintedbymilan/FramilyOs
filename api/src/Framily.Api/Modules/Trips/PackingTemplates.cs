namespace Framily.Api.Modules.Trips;

public sealed record PackingTemplate(string Key, string TitleEn, string TitleNl, IReadOnlyList<(string En, string Nl)> Items)
{
    public string Title(string locale) => locale == "nl" ? TitleNl : TitleEn;

    public IEnumerable<string> ItemTexts(string locale) => Items.Select(item => locale == "nl" ? item.Nl : item.En);
}

public static class PackingTemplates
{
    private static readonly (string En, string Nl)[] Basics =
    [
        ("Passport or ID card", "Paspoort of identiteitskaart"),
        ("Wallet, cards and cash", "Portemonnee, kaarten en contant geld"),
        ("Phone and charger", "Telefoon en oplader"),
        ("Medication", "Medicijnen"),
        ("Toiletries", "Toiletartikelen"),
        ("Underwear and socks", "Ondergoed en sokken"),
    ];

    public static readonly IReadOnlyList<PackingTemplate> All =
    [
        new("beach", "Beach trip", "Strandreis",
        [
            .. Basics,
            ("Swimwear", "Zwemkleding"),
            ("Sunscreen", "Zonnebrand"),
            ("Sunglasses", "Zonnebril"),
            ("Beach towel", "Strandlaken"),
            ("Flip-flops", "Slippers"),
            ("Sun hat", "Zonnehoed"),
            ("After-sun lotion", "Aftersun"),
            ("Reusable water bottle", "Herbruikbare drinkfles"),
        ]),
        new("city", "City trip", "Stedentrip",
        [
            .. Basics,
            ("Comfortable walking shoes", "Comfortabele wandelschoenen"),
            ("Power bank", "Powerbank"),
            ("Day backpack", "Dagrugzak"),
            ("Umbrella or rain jacket", "Paraplu of regenjas"),
            ("Travel adapter", "Reisstekker"),
            ("Offline maps and tickets", "Offline kaarten en tickets"),
            ("Light jacket", "Lichte jas"),
        ]),
        new("camping", "Camping", "Kamperen",
        [
            .. Basics,
            ("Tent and pegs", "Tent en haringen"),
            ("Sleeping bag", "Slaapzak"),
            ("Sleeping mat", "Slaapmat"),
            ("Headlamp or torch", "Hoofdlamp of zaklamp"),
            ("Camping stove and fuel", "Campingkooktoestel en brandstof"),
            ("Cooking pots and cutlery", "Kookpannen en bestek"),
            ("First aid kit", "EHBO-set"),
            ("Insect repellent", "Insectenwerend middel"),
            ("Rain jacket", "Regenjas"),
            ("Matches or lighter", "Lucifers of aansteker"),
        ]),
        new("winter", "Winter trip", "Wintervakantie",
        [
            .. Basics,
            ("Warm jacket", "Warme jas"),
            ("Thermal underwear", "Thermisch ondergoed"),
            ("Gloves", "Handschoenen"),
            ("Hat and scarf", "Muts en sjaal"),
            ("Waterproof boots", "Waterdichte laarzen"),
            ("Wool socks", "Wollen sokken"),
            ("Lip balm and moisturiser", "Lippenbalsem en vochtinbrengende crème"),
            ("Ski pass or gear", "Skipas of uitrusting"),
        ]),
        new("festival", "Festival", "Festival",
        [
            .. Basics,
            ("Festival ticket or wristband", "Festivalticket of polsbandje"),
            ("Earplugs", "Oordoppen"),
            ("Rain poncho", "Regenponcho"),
            ("Power bank", "Powerbank"),
            ("Sunscreen", "Zonnebrand"),
            ("Reusable cup", "Herbruikbare beker"),
            ("Wet wipes", "Vochtige doekjes"),
            ("Tent and sleeping bag", "Tent en slaapzak"),
            ("Comfortable shoes", "Comfortabele schoenen"),
        ]),
    ];

    public static PackingTemplate? Find(string? key) =>
        key is null ? null : All.FirstOrDefault(template => string.Equals(template.Key, key.Trim(), StringComparison.OrdinalIgnoreCase));
}
