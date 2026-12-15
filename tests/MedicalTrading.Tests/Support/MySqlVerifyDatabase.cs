namespace MedicalTrading.Tests.Support;

/// <summary>
/// Tests that use the scratch database &lt;db&gt;_verify on MySQL share this collection, so they never run at the same time
/// (each one creates and drops that database).
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MySqlVerifyDatabase
{
    public const string Name = "MySQL verify database";
}
