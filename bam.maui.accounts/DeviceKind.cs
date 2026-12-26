namespace Bam.Maui.Accounts;

/// <summary>
/// What kind of device a key is on. It's all the chain learns about a device: its name there is the kind and a number,
/// "Phone 1", never a name a person typed (threeheadz-tracker#62, Q17 a). A friendly name lives off the chain, in the
/// device's whatit.is profile, where it can be changed and deleted.
/// </summary>
public enum DeviceKind
{
    /// <summary>A phone.</summary>
    Phone,

    /// <summary>A tablet.</summary>
    Tablet,

    /// <summary>A desktop or laptop computer.</summary>
    Computer,

    /// <summary>Anything else.</summary>
    Device
}
