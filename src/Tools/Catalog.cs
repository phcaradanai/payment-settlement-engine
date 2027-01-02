namespace Pse.Tools;

public sealed record DemoProduct(string Art, string Name, int Baht);
/// <param name="Busy">How many customers come on an ordinary day.</param>
/// <param name="Hook">Where its notifications go. The bookshop's receiver always fails, to show the dead-letter list.</param>
public sealed record DemoShop(Guid Id, string Name, string Category, int FeeBps, int Busy, string Address, string Hook, DemoProduct[] Products);

/// <summary>The synthetic market street. Names are in both languages, the way menus are in Thailand.</summary>
public static class Catalog
{
    /// <summary>Has the form of a mobile number and belongs to nobody, so that a demo code that somebody scans cannot send money to a stranger.</summary>
    public const string PromptPay = "0000000000";
    /// <summary>What a demo merchant may owe us: 5,000 baht.</summary>
    public const long Limit = 500_000;

    public static readonly DemoShop[] Shops =
    [
        Shop(1, "Mango Stall", "fruit", 300, 26, "Stall 4, Market Street", "/sink/mango",
            ("mango-sticky-rice", "ข้าวเหนียวมะม่วง Mango sticky rice", 120), ("mango", "มะม่วงน้ำดอกไม้ Mango", 60), ("smoothie", "มะม่วงปั่น Mango smoothie", 45), ("watermelon", "แตงโม Watermelon", 30), ("coconut", "มะพร้าวน้ำหอม Coconut", 40), ("banana", "กล้วยหอม Bananas", 35), ("durian", "ทุเรียน Durian", 180), ("pineapple", "สับปะรด Pineapple", 30)),
        Shop(2, "Noodle Bar", "noodles", 250, 34, "12 Market Street", "/sink/noodle",
            ("noodle-soup", "ก๋วยเตี๋ยวเรือ Boat noodles", 50), ("tom-yum", "ก๋วยเตี๋ยวต้มยำ Tom yum noodles", 60), ("fried-noodles", "ผัดไทย Pad thai", 60), ("dumplings", "ขนมจีบ Dumplings", 50), ("meatballs", "ลูกชิ้น Meatballs", 40), ("thai-tea", "ชาไทย Thai tea", 35), ("water", "น้ำเปล่า Water", 10)),
        Shop(3, "Quiet Bookshop", "books", 275, 7, "18 Market Street", "/sink/bookshop?fail=1",
            ("book", "นิยาย Paperback", 285), ("comic", "การ์ตูน Comic", 95), ("notebook", "สมุดบันทึก Notebook", 60), ("pen", "ปากกา Pen", 15), ("atlas", "แผนที่โลก Atlas", 950)),
        Shop(4, "Morning Cup", "cafe", 275, 30, "20 Market Street", "/sink/cafe",
            ("iced-coffee", "กาแฟเย็น Iced coffee", 60), ("coffee", "ลาเต้ร้อน Latte", 65), ("thai-tea", "ชาไทย Thai tea", 45), ("matcha", "มัทฉะ Matcha", 70), ("cake", "เค้ก Cake", 85), ("croissant", "ครัวซองต์ Croissant", 65), ("cookie", "คุกกี้ Cookie", 35)),
        Shop(5, "Bua Flowers", "flowers", 300, 6, "Stall 9, Market Street", "/sink/flowers",
            ("garland", "พวงมาลัย Garland", 30), ("rose", "กุหลาบ Rose", 40), ("bouquet", "ช่อดอกไม้ Bouquet", 590), ("orchid", "กล้วยไม้ Orchid", 250), ("potted-plant", "ต้นไม้กระถาง Potted plant", 120)),
        Shop(6, "Corner Grocery", "grocery", 200, 40, "1 Market Street", "/sink/grocery",
            ("water", "น้ำเปล่า Water", 10), ("soda", "น้ำอัดลม Soda", 20), ("eggs", "ไข่ไก่ Eggs", 65), ("rice-bag", "ข้าวสาร Rice", 220), ("milk", "นม Milk", 48), ("crisps", "มันฝรั่งทอด Crisps", 20), ("instant-noodles", "บะหมี่กึ่งสำเร็จรูป Instant noodles", 8), ("soap", "สบู่ Soap", 25)),
        Shop(7, "Thread & Dye", "clothes", 300, 8, "24 Market Street", "/sink/clothes",
            ("shirt", "เสื้อยืด T-shirt", 290), ("trousers", "กางเกง Trousers", 490), ("dress", "ชุดเดรส Dress", 590), ("cap", "หมวก Cap", 190), ("shoes", "รองเท้า Shoes", 790), ("bag", "กระเป๋า Bag", 450)),
        Shop(8, "Baan Ya", "pharmacy", 225, 15, "3 Market Street", "/sink/pharmacy",
            ("pills", "ยาแก้ปวด Painkillers", 45), ("syrup", "ยาแก้ไอ Cough syrup", 85), ("mask", "หน้ากาก Masks", 40), ("plaster", "พลาสเตอร์ Plasters", 25), ("thermometer", "ปรอทวัดไข้ Thermometer", 120)),
    ];

    private static DemoShop Shop(int n, string name, string category, int fee, int busy, string address, string hook, params (string Art, string Name, int Baht)[] products) =>
        new(new Guid($"01900000-0000-7000-8000-00000000a00{n}"), name, category, fee, busy, address, hook, [.. products.Select(p => new DemoProduct(p.Art, p.Name, p.Baht))]);
}
