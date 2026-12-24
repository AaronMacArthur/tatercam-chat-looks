using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace ChatLooks;

internal sealed class Entry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    public bool Enabled { get; set; }
}

internal sealed class Preferences
{
    public string Code { get; set; } = "";
    public ChannelInfo? Channel { get; set; }
    public bool Listen { get; set; }
    public int Seconds { get; set; } = 10;
    public List<Entry> Mappings { get; set; } = new();
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaterCam Chat Looks");
    public static readonly string FileName = Path.Combine(Folder,"settings.bin");

    public static Preferences Read(string file)
    {
        if (!File.Exists(file)) return new();
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser);
        var p = JsonSerializer.Deserialize<Preferences>(bytes) ?? throw new InvalidDataException();
        if (p.Seconds is not (5 or 10 or 15 or 30 or 60)) p.Seconds = 10;
        if (!Discovery.ValidId(p.Channel?.Id) || string.IsNullOrWhiteSpace(p.Channel?.Name) ||
            (p.Channel.VideoId!=null && !Discovery.ValidVideoId(p.Channel.VideoId))) p.Channel=null;
        if (p.Mappings == null || p.Mappings.Any(e => e?.Command == null || e.Name == null || e.Id == null))
            throw new InvalidDataException();
        if (p.Channel==null || string.IsNullOrEmpty(p.Code) || p.Error()!=null) p.Listen=false;
        return p;
    }

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(this), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(file+".new", bytes);
        File.Move(file+".new",file,true);
    }

    public string Suggest(Look look,int index)
    {
        var reserved=Mappings.Where(m=>m.Id!=look.Id).Select(m=>m.Command).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Suggest(look,index,reserved);
    }

    private static string Suggest(Look look,int index,HashSet<string> commands)
    {
        var slug=Regex.Replace(look.Name.Normalize(System.Text.NormalizationForm.FormD).ToLowerInvariant(), "[^a-z0-9]", "");
        if (slug.Length==0) slug="look"+(index+1);
        var stem="!"+slug[..Math.Min(26,slug.Length)];
        var value=stem;
        for(int n=2;!commands.Add(value);n++)value=stem+n;
        return value;
    }

    // Never arm a Look that was added, renamed, or replaced since setup.
    public void Refresh(List<Look> looks)
    {
        var known = Mappings;
        var commands = new HashSet<string>(known.Select(m=>m.Command),StringComparer.OrdinalIgnoreCase);
        Mappings = looks.Select((look,i) => {
            var prior = known.Find(x => x.Id==look.Id && x.Name==look.Name);
            if (prior != null) return prior;
            return new Entry {Id=look.Id, Name=look.Name, Command=Suggest(look,i,commands)};
        }).ToList();
    }

    public string? Error()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Mappings.Where(m => m.Enabled))
        {
            if (!Commands.Valid(item.Command)) return "Use ! followed by 1–32 letters, digits, underscores or dashes.";
            if (!used.Add(item.Command)) return "Choose a different command. " + item.Command + " is already in use.";
        }
        return used.Count == 0 ? "Select at least one Look for chat." : null;
    }
}

internal record ChatLine(string Id,long When,string Text);
internal record ChatResult(string Mode,ChatLine[] Batch,int Count);
internal sealed class Commands
{
    private readonly HashSet<string> ids = new();
    private readonly Queue<string> seen = new();
    private long after=long.MaxValue;
    private long next;
    public static bool Valid(string? text) => text is {Length:>=2 and <=33} && Regex.IsMatch(text,@"\A![a-zA-Z0-9_-]+\z");
    public void Arm(long now) => after=now;
    public void Disarm() => after=long.MaxValue;
    public void Cooldown(long now,int seconds) => next=now+seconds*1000L;
    public Entry? Accept(ChatLine line,Preferences p,long now,bool busy)
    {
        if (line.Id is not {Length:>0 and <=256} || !Valid(line.Text) || !ids.Add(line.Id)) return null;
        seen.Enqueue(line.Id);
        if (seen.Count>2048) ids.Remove(seen.Dequeue());
        if (busy || !p.Listen || now < next || line.When <= after || line.When <= now - 30000 ||
            line.When > now+5000 || line.When < next || p.Error()!=null) return null;
        var target = p.Mappings.FirstOrDefault(m => m.Enabled &&
            String.Equals(m.Command,line.Text,StringComparison.OrdinalIgnoreCase));
        if (target!=null) Cooldown(now,p.Seconds);
        return target;
    }
}
