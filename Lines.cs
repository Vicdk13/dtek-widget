namespace DtekWidget;

/// <summary>A queue the user wants to follow besides the flat's own (with a label of their choosing).</summary>
public sealed class ExtraLine
{
    public string Group { get; set; } = "";
    public string Label { get; set; } = "";
}

/// <summary>One extra queue shown as its own thin strip: another cable of the house, the lift, etc.</summary>
public sealed class Line
{
    public string Group = "";
    public string Label = "";
    public string QueueName = "";   // "черга 1.1"
    public Snapshot Data = new();

    public string Title => Label == "" ? QueueName : $"{Label} ({QueueName})";
    /// <summary>"Під'їзд/ліфт (1.1)" — short form for status lines.</summary>
    public string Short => Label == "" ? QueueName : $"{char.ToUpper(Label[0])}{Label[1..]} ({QueueName.Replace("черга ", "")})";

    /// <summary>
    /// Extra lines, in order: the house's other cables from the site, the entrance/lift queue,
    /// then the user's own queues. The flat's main queue and duplicates are left out.
    /// </summary>
    public static List<Line> Build(Snapshot snap, Settings s)
    {
        var list = new List<Line>();
        var seen = new HashSet<string> { snap.Group };
        void Add(string group, string label)
        {
            if (string.IsNullOrEmpty(group) || !seen.Add(group) || !snap.All.TryGetValue(group, out var days)) return;
            string name = (snap.Names.TryGetValue(group, out var n) ? n : group.Replace("GPV", "Черга ")).Replace("Черга", "черга");
            list.Add(new Line
            {
                Group = group, Label = label, QueueName = name,
                Data = new Snapshot { Group = group, GroupName = name, Days = days.OrderBy(d => d.Day).ToList() }
            });
        }
        int cable = 2;
        foreach (var g in snap.HouseGroups.Concat(s.HouseGroupsSeen).Distinct())
            if (g != snap.Group && !(s.ExtraLines ?? new()).Any(e => e.Group == g) && g != s.EntranceGroup)
                Add(g, $"лінія {cable++} будинку");
        Add(s.EntranceGroup ?? "", "під'їзд/ліфт");
        foreach (var e in s.ExtraLines ?? new()) Add(e.Group, e.Label.Trim());
        return list;
    }
}
