namespace NavLab;

/// <summary>
/// One thing the bench can do, named on the command line (<c>navlab scene 129</c>). Every class in this project
/// that has this interface and a constructor without parameters is found by itself: a new command is a new file,
/// nothing else changes.
/// </summary>
public interface ICommand
{
    /// <summary>The word that calls it.</summary>
    string Name { get; }

    /// <summary>Its arguments and what it does, one or two lines, shown by <c>navlab help</c>.</summary>
    string Help { get; }

    /// <summary>Runs it with the arguments after its name; the number it returns ends the process (0 = fine).</summary>
    int Run(string[] args, Bench bench);
}
