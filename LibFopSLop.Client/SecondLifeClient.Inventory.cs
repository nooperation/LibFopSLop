using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{

    public enum OutfitInitializationStage
    {
        Unavailable,
        AvatarNotObserved,
        CurrentOutfitFetchFailed,
        CurrentOutfitEmpty,
        BakeFailed,
        BakeRejected,
        VersionMismatch,
        BakeAccepted,
        AlreadyCurrent,
        SimulatorConfirmed,
        SimulatorConfirmationTimedOut,
    }

    public sealed record OutfitInitializationEvent(OutfitInitializationStage Stage, int? CofVersion = null, GridErrorCode? ErrorCode = null,
        string? Message = null) : ClientEvent;
}
