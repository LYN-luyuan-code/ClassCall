namespace ClassCall.Protocol;

public static class MessageTypes
{
    public const string Hello = "hello";
    public const string Pair = "pair";
    public const string Revoke = "revoke";
    public const string Health = "health";
    public const string Announce = "announce";
    public const string EventStatus = "eventStatus";
    public const string Error = "error";
}

public static class AnnouncementStates
{
    public const string Accepted = "accepted";
    public const string Duplicate = "duplicate";
    public const string Expired = "expired";
    public const string Invalid = "invalid";
    public const string Unauthorized = "unauthorized";
    public const string MaskShown = "maskShown";
    public const string OverlayShown = "overlayShown";
    public const string Completed = "completed";
    public const string Interrupted = "interrupted";
    public const string Failed = "failed";
}

public static class ErrorCodes
{
    public const string InvalidRequest = "invalidRequest";
    public const string UnsupportedVersion = "unsupportedVersion";
    public const string Unauthorized = "unauthorized";
    public const string PairingLocked = "pairingLocked";
    public const string PairingFailed = "pairingFailed";
    public const string InternalError = "internalError";
}
