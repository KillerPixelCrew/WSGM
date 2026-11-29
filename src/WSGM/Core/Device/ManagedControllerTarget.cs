namespace WSGM.Core;

/// <summary>Controller identity exposed to applications while management is active.</summary>
public enum ManagedControllerTarget
{
    /// <summary>Rich Steam Deck-compatible composite target.</summary>
    SteamDeckComposite,

    /// <summary>Widely compatible Xbox 360 target.</summary>
    Xbox360,

    /// <summary>DualShock 4 target with native motion where supported.</summary>
    DualShock4,

    /// <summary>Standard DualSense USB target with native motion where supported.</summary>
    DualSense,

    /// <summary>DualSense Edge USB target with native motion and two rear paddles.</summary>
    DualSenseEdge
}
