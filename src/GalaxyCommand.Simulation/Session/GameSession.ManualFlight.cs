namespace GalaxyCommand.Simulation;

public sealed partial class GameSession
{
    /// <summary>Reads the current manual control state at the authoritative time.</summary>
    public ManualFlightSnapshot? ManualFlight
    {
        get
        {
            EnsureHealthy();
            return _runtime.CaptureManualFlight();
        }
    }

    /// <summary>Reports the last forced release until the next successful takeover.</summary>
    public ManualFlightLoss? LastManualFlightLoss
    {
        get
        {
            EnsureHealthy();
            return _runtime.LastManualFlightLoss;
        }
    }

    /// <summary>Reports the latest coordinate-limit stop while keeping the controlled ship available.</summary>
    public ManualFlightBoundaryStop? LastManualFlightBoundaryStop
    {
        get
        {
            EnsureHealthy();
            return _runtime.LastManualFlightBoundaryStop;
        }
    }
}
