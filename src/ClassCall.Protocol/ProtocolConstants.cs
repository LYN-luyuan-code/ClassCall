namespace ClassCall.Protocol;

public static class ProtocolConstants
{
    public const int Version = 1;
    public const int MaximumFrameLength = 1024 * 1024;
    public const int PairingPinLength = 4;
    public const int PairingKeyDerivationIterations = 120_000;
    public const int DeviceTokenBytes = 32;
}
