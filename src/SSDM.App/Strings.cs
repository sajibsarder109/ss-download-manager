namespace SSDM.App;

/// <summary>UI strings: English + Bengali (বাংলা). Language is chosen in Options.</summary>
public static class Strings
{
    public static string Language { get; set; } = "en";

    private static readonly Dictionary<string, (string En, string Bn)> Table = new()
    {
        ["AddUrl"] = ("Add URL", "URL যোগ করুন"),
        ["Resume"] = ("Resume", "চালু করুন"),
        ["Pause"] = ("Pause", "বিরতি"),
        ["Delete"] = ("Delete", "মুছুন"),
        ["Options"] = ("Options", "সেটিংস"),
        ["AllDownloads"] = ("All Downloads", "সব ডাউনলোড"),
        ["Compressed"] = ("Compressed", "সংকুচিত"),
        ["Documents"] = ("Documents", "ডকুমেন্ট"),
        ["Music"] = ("Music", "গান"),
        ["Programs"] = ("Programs", "প্রোগ্রাম"),
        ["Video"] = ("Video", "ভিডিও"),
        ["Finished"] = ("Finished", "সম্পন্ন"),
        ["Unfinished"] = ("Unfinished", "অসম্পন্ন"),
        ["FileName"] = ("File Name", "ফাইলের নাম"),
        ["Size"] = ("Size", "আকার"),
        ["Status"] = ("Status", "অবস্থা"),
        ["TimeLeft"] = ("Time Left", "বাকি সময়"),
        ["TransferRate"] = ("Transfer Rate", "গতি"),
        ["LastTry"] = ("Last Try Date", "শেষ চেষ্টা"),
        ["Search"] = ("Search downloads…", "ডাউনলোড খুঁজুন…"),
        ["StartDownload"] = ("Start Download", "ডাউনলোড শুরু করুন"),
        ["DownloadLater"] = ("Download Later", "পরে ডাউনলোড"),
        ["Cancel"] = ("Cancel", "বাতিল"),
        ["Open"] = ("Open", "খুলুন"),
        ["OpenFolder"] = ("Open Folder", "ফোল্ডার খুলুন"),
        ["Close"] = ("Close", "বন্ধ করুন"),
        ["FreeForever"] = ("Completely free — no serial key, no trial, no registration popups, ever.",
                           "সম্পূর্ণ ফ্রি — কোনো সিরিয়াল কী নেই, ট্রায়াল নেই, রেজিস্ট্রেশন পপআপ নেই।"),
    };

    public static string T(string key) =>
        Table.TryGetValue(key, out var pair)
            ? (Language == "bn" ? pair.Bn : pair.En)
            : key;
}
