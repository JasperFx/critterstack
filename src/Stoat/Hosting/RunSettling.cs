namespace Stoat.Hosting;

/// <summary>
/// Run settling's default here (critterstack#60, bobcat#886): a finished run quiet for this long keeps only its outcomes in
/// memory, as <c>bobcat ui</c> does. <c>Program.cs</c> puts it under every other configuration source.
/// </summary>
public static class RunSettling
{
    public const string Key = "Monitor:SettleSeconds";

    public const int DefaultSeconds = 30;
}
