namespace RiffRelay;

public sealed record Tuning(string Name, (string Note, int Oct)[] Strings)
{
    public override string ToString() => L.T(Name);

    /// <summary>Kalın telden inceye.</summary>
    public static readonly Tuning[] All =
    [
        new("Standart (E A D G B E)", [("E", 2), ("A", 2), ("D", 3), ("G", 3), ("B", 3), ("E", 4)]),
        new("Yarım ses pes (E♭)", [("D♯", 2), ("G♯", 2), ("C♯", 3), ("F♯", 3), ("A♯", 3), ("D♯", 4)]),
        new("Tam ses pes (D)", [("D", 2), ("G", 2), ("C", 3), ("F", 3), ("A", 3), ("D", 4)]),
        new("Drop D", [("D", 2), ("A", 2), ("D", 3), ("G", 3), ("B", 3), ("E", 4)]),
        new("Drop C", [("C", 2), ("G", 2), ("C", 3), ("F", 3), ("A", 3), ("D", 4)]),
        new("Open G", [("D", 2), ("G", 2), ("D", 3), ("G", 3), ("B", 3), ("D", 4)]),
        new("DADGAD", [("D", 2), ("A", 2), ("D", 3), ("G", 3), ("A", 3), ("D", 4)]),
    ];
}
