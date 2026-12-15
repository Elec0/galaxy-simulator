using GalaxyCommand.Simulation;

namespace GalaxyCommand.Simulation.Tests;

public sealed class GameSessionManualFlightTests
{
    [Fact]
    public void ArmedCruiseAppliesFullForwardThrustAndCanBeCancelled()
    {
        using GameSession session = GameSessionTestFixture.Create();
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new ToggleManualCruiseCommand(ship));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.StrafeLeft));
        session.AdvanceTo(new SimulationTime(1000));

        Assert.Equal(ManualCruiseState.Armed, session.ManualFlight?.CruiseState);
        ShipVelocity armedVelocity = Assert.Single(session.CaptureSnapshot().Ships).Velocity;
        Assert.InRange(armedVelocity.MillimetersPerSecondX, 9_700, 10_100);
        Assert.Equal(0, armedVelocity.MillimetersPerSecondY);

        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.None));
        ExpectAccepted(session, new ToggleManualCruiseCommand(ship));
        session.AdvanceTo(new SimulationTime(2000));

        Assert.Equal(ManualCruiseState.Off, session.ManualFlight?.CruiseState);
        Assert.True(Assert.Single(session.CaptureSnapshot().Ships).Velocity.MillimetersPerSecondX < armedVelocity.MillimetersPerSecondX);
    }

    [Fact]
    public void CruiseEngagesAtTheGateWithoutJumpingAndSteersWithReducedAuthority()
    {
        using GameSession session = GameSessionTestFixture.Create();
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new ToggleManualCruiseCommand(ship));
        session.AdvanceTo(new SimulationTime(44_000));
        Assert.Equal(ManualCruiseState.Armed, session.ManualFlight?.CruiseState);

        session.AdvanceTo(new SimulationTime(45_100));

        GameShipSnapshot entry = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.Equal(ManualCruiseState.Cruising, session.ManualFlight?.CruiseState);
        Assert.InRange(entry.Velocity.MillimetersPerSecondX, 270_000, 271_000);

        session.AdvanceTo(new SimulationTime(50_000));
        long settled = NoseVelocity(Assert.Single(session.CaptureSnapshot().Ships));
        Assert.InRange(settled, 550_000, 1_354_584);
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.TurnRight));
        session.AdvanceTo(new SimulationTime(51_000));

        GameShipSnapshot steered = Assert.Single(session.CaptureSnapshot().Ships);
        int turn = entry.Heading.ShortestTurnTo(steered.Heading);
        Assert.InRange(turn, 1, 44_999);
        Assert.NotEqual(0, steered.Velocity.MillimetersPerSecondY);
    }

    [Fact]
    public void CruiseStaysArmedAboveEntrySpeedWhileTheCourseIsMisaligned()
    {
        using GameSession session = GameSessionTestFixture.Create();
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward));
        session.AdvanceTo(new SimulationTime(80_000));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.TurnRight));
        session.AdvanceTo(new SimulationTime(81_000));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.None));
        GameShipSnapshot misaligned = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.True(ManeuverVector.SpeedMagnitude(misaligned.Velocity) >= 270_000);

        ExpectAccepted(session, new ToggleManualCruiseCommand(ship));
        Assert.Equal(ManualCruiseState.Armed, session.ManualFlight?.CruiseState);
        Assert.Equal(misaligned.Velocity, Assert.Single(session.CaptureSnapshot().Ships).Velocity);

        session.AdvanceTo(new SimulationTime(170_000));
        Assert.Equal(ManualCruiseState.Cruising, session.ManualFlight?.CruiseState);
    }

    [Fact]
    public void CruiseDropoutCoastsOnTheSameCurveUntilOrdinaryControlsReturn()
    {
        using GameSession session = GameSessionTestFixture.Create();
        using GameSession neutral = GameSessionTestFixture.Create();
        ShipId ship = GameSessionTestFixture.Ship;
        foreach (GameSession current in new[] { session, neutral })
        {
            ExpectAccepted(current, new TakeManualFlightControlCommand(ship));
            ExpectAccepted(current, new ToggleManualCruiseCommand(ship));
            current.AdvanceTo(new SimulationTime(55_000));
        }

        ExpectAccepted(session, new ToggleManualCruiseCommand(ship));
        ExpectAccepted(neutral, new ReleaseManualFlightControlCommand(ship));
        session.AdvanceTo(new SimulationTime(57_000));
        neutral.AdvanceTo(new SimulationTime(57_000));

        Assert.Equal(ManualCruiseState.Dropout, session.ManualFlight?.CruiseState);
        Assert.Equal(Assert.Single(neutral.CaptureSnapshot().Ships).Velocity, Assert.Single(session.CaptureSnapshot().Ships).Velocity);
        Assert.Equal(Assert.Single(neutral.CaptureSnapshot().Ships).Position, Assert.Single(session.CaptureSnapshot().Ships).Position);

        session.AdvanceTo(new SimulationTime(90_000));
        Assert.Equal(ManualCruiseState.Off, session.ManualFlight?.CruiseState);
        Assert.InRange(NoseVelocity(Assert.Single(session.CaptureSnapshot().Ships)), 0, 270_000);
    }

    [Fact]
    public void SavingMidCruiseRampPreservesItsProgressAndMotion()
    {
        using GameSession session = GameSessionTestFixture.Create(navigation:
            new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(100)));
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new ToggleManualCruiseCommand(ship));
        session.AdvanceTo(new SimulationTime(47_025));
        Assert.Equal(ManualCruiseState.Cruising, session.ManualFlight?.CruiseState);
        Assert.InRange(session.ManualFlight!.CruiseElapsed!.Value.Milliseconds, 1_000UL, 3_000UL);

        using GameSession restored = RoundTrip(session);
        Assert.Equal(session.ManualFlight, restored.ManualFlight);
        session.AdvanceTo(new SimulationTime(49_000));
        restored.AdvanceTo(new SimulationTime(49_000));

        Assert.Equal(Assert.Single(session.CaptureSnapshot().Ships).Position, Assert.Single(restored.CaptureSnapshot().Ships).Position);
        Assert.Equal(Assert.Single(session.CaptureSnapshot().Ships).Velocity, Assert.Single(restored.CaptureSnapshot().Ships).Velocity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnExplicitOffCruiseCheckpointAllowsNoRampOrigin(bool hasRampOrigin)
    {
        using GameSession session = GameSessionTestFixture.Create(navigation:
            new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(100)));
        ExpectAccepted(session, new TakeManualFlightControlCommand(GameSessionTestFixture.Ship));
        GameSessionCheckpoint checkpoint = Assert.IsType<GameSessionCheckpoint>(session.CaptureCheckpoint().Value);

        CheckpointResult<GameSession> restoration = GameSession.RestoreCheckpoint(checkpoint with
        {
            ManualFlight = checkpoint.ManualFlight! with
            {
                Cruise = new(ManualCruiseState.Off, hasRampOrigin ? SimulationTime.Zero : null),
            },
        });

        using GameSession? restored = restoration.Value;
        Assert.Equal(!hasRampOrigin, restoration.IsSuccess);
        if (restored is not null)
            Assert.Equal(ManualCruiseState.Off, restored.ManualFlight?.CruiseState);
    }

    [Fact]
    public void ThrottleFullStopDropsOutBeforeBraking()
    {
        using GameSession session = GameSessionTestFixture.Create();
        using GameSession normalDropout = GameSessionTestFixture.Create();
        ShipId ship = GameSessionTestFixture.Ship;
        foreach (GameSession current in new[] { session, normalDropout })
        {
            ExpectAccepted(current, new TakeManualFlightControlCommand(ship));
            ExpectAccepted(current, new SetManualFlightModeCommand(ship, ManualFlightMode.Throttle));
            ExpectAccepted(current, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward));
            current.AdvanceTo(new SimulationTime(1000));
            ExpectAccepted(current, new SetManualFlightInputCommand(ship, ManualFlightInput.None));
            ExpectAccepted(current, new ToggleManualCruiseCommand(ship));
            current.AdvanceTo(new SimulationTime(55_000));
        }

        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.FullStop));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.None));
        ExpectAccepted(normalDropout, new ToggleManualCruiseCommand(ship));
        session.AdvanceTo(new SimulationTime(57_000));
        normalDropout.AdvanceTo(new SimulationTime(57_000));

        Assert.Equal(ManualCruiseState.Dropout, session.ManualFlight?.CruiseState);
        Assert.Equal(0, session.ManualFlight?.TargetVelocityMillimetersPerSecond);
        Assert.Equal(300_000, normalDropout.ManualFlight?.TargetVelocityMillimetersPerSecond);
        Assert.Equal(Assert.Single(normalDropout.CaptureSnapshot().Ships).Velocity, Assert.Single(session.CaptureSnapshot().Ships).Velocity);

        session.AdvanceTo(new SimulationTime(200_000));
        Assert.Equal(ManualCruiseState.Off, session.ManualFlight?.CruiseState);
        Assert.Equal(ShipVelocity.Zero, Assert.Single(session.CaptureSnapshot().Ships).Velocity);
    }

    [Fact]
    public void TakingControlSuspendsWorkWithoutChangingHeadingOrVelocity()
    {
        using GameSession session = GameSessionTestFixture.Create();
        Move(session, 1000, OrderPlacement.ReplaceAll);
        Move(session, 2000, OrderPlacement.Append);
        session.AdvanceTo(new SimulationTime(1000));
        GameShipSnapshot before = Assert.Single(session.CaptureSnapshot().Ships);

        ExpectAccepted(session, new TakeManualFlightControlCommand(GameSessionTestFixture.Ship));

        GameShipSnapshot during = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.Equal(GameSessionTestFixture.Ship, session.ManualFlight?.ShipId);
        Assert.Equal(before.Heading, during.Heading);
        Assert.Equal(before.Velocity, during.Velocity);
        Assert.Equal(2, during.SuspendedOrders.Count);
        Assert.Null(during.CurrentOrder);
    }

    [Fact]
    public void ReplacingAndAppendingWhileFlyingDefersNewOrdersUntilRelease()
    {
        using GameSession session = GameSessionTestFixture.Create();
        Move(session, 1000, OrderPlacement.ReplaceAll);
        ExpectAccepted(session, new TakeManualFlightControlCommand(GameSessionTestFixture.Ship));

        Move(session, 2000, OrderPlacement.ReplaceAll);
        Move(session, 3000, OrderPlacement.Append);

        GameShipSnapshot during = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.Null(during.CurrentOrder);
        Assert.Equal([GameSessionTestFixture.Destination(2000, 0), GameSessionTestFixture.Destination(3000, 0)],
            during.SuspendedOrders.Select(order => order.Destination));

        ExpectAccepted(session, new ReleaseManualFlightControlCommand(GameSessionTestFixture.Ship));

        GameShipSnapshot after = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.Null(session.ManualFlight);
        Assert.Equal(GameSessionTestFixture.Destination(2000, 0), after.CurrentOrder?.Destination);
        Assert.Equal(GameSessionTestFixture.Destination(3000, 0), Assert.Single(after.QueuedOrders).Destination);
    }

    [Fact]
    public void SaveRoundTripRestoresThrottleAndSuspendedOrdersWithoutHeldFlightKeys()
    {
        using GameSession session = GameSessionTestFixture.Create(navigation:
            new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(100)));
        Move(session, 2000, OrderPlacement.ReplaceAll);
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new SetManualFlightModeCommand(ship, ManualFlightMode.Throttle));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward | ManualFlightInput.TurnRight));
        session.AdvanceTo(new SimulationTime(1000));
        ManualFlightSnapshot before = session.ManualFlight!;
        Assert.True(before.TargetVelocityMillimetersPerSecond > 0);
        ShipHeading headingBefore = Assert.Single(session.CaptureSnapshot().Ships).Heading;

        using GameSession restored = RoundTrip(session);

        Assert.Equal(before, restored.ManualFlight);
        Assert.Single(Assert.Single(restored.CaptureSnapshot().Ships).SuspendedOrders);
        restored.AdvanceTo(new SimulationTime(2000));
        Assert.Equal(before, restored.ManualFlight);
        Assert.Equal(headingBefore, Assert.Single(restored.CaptureSnapshot().Ships).Heading);
    }

    [Fact]
    public void APreviouslyValidLegacyReverseThrottleTargetSurvivesRestore()
    {
        using GameSession session = GameSessionTestFixture.Create(navigation:
            new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(100)));
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new SetManualFlightModeCommand(ship, ManualFlightMode.Throttle));
        GameSessionCheckpoint checkpoint = Assert.IsType<GameSessionCheckpoint>(session.CaptureCheckpoint().Value);
        const long legacyTarget = -300_000;

        CheckpointResult<GameSession> restoration = GameSession.RestoreCheckpoint(checkpoint with
        {
            ManualFlight = checkpoint.ManualFlight! with { TargetVelocityMillimetersPerSecond = legacyTarget },
        });

        Assert.True(restoration.IsSuccess, restoration.Failure?.Message);
        using GameSession restored = restoration.Value!;
        restored.AdvanceTo(new SimulationTime(1000));
        Assert.Equal(legacyTarget, restored.ManualFlight?.TargetVelocityMillimetersPerSecond);
        Assert.True(NoseVelocity(Assert.Single(restored.CaptureSnapshot().Ships)) < 0);
    }

    [Fact]
    public void ThrottleReductionKeepsThrustWhileTheShipIsStillBelowItsTarget()
    {
        using GameSession session = GameSessionTestFixture.Create();
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new SetManualFlightModeCommand(ship, ManualFlightMode.Throttle));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward));
        session.AdvanceTo(new SimulationTime(1000));
        long before = NoseVelocity(Assert.Single(session.CaptureSnapshot().Ships));

        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.ReverseOrBrake));
        session.AdvanceTo(new SimulationTime(1100));

        Assert.True(NoseVelocity(Assert.Single(session.CaptureSnapshot().Ships)) > before);
        Assert.Equal(270_000, session.ManualFlight?.TargetVelocityMillimetersPerSecond);
    }

    [Fact]
    public void ForwardThrustAndStrafeActIndependentlyThroughManualCommands()
    {
        using GameSession straight = GameSessionTestFixture.Create();
        using GameSession diagonal = GameSessionTestFixture.Create();
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(straight, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(diagonal, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(straight, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward));
        ExpectAccepted(diagonal, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward | ManualFlightInput.StrafeLeft));

        straight.AdvanceTo(new SimulationTime(1000));
        diagonal.AdvanceTo(new SimulationTime(1000));

        ShipVelocity forward = Assert.Single(straight.CaptureSnapshot().Ships).Velocity;
        ShipVelocity strafe = Assert.Single(diagonal.CaptureSnapshot().Ships).Velocity;
        Assert.InRange(strafe.MillimetersPerSecondX, forward.MillimetersPerSecondX - 10, forward.MillimetersPerSecondX + 10);
        Assert.InRange(strafe.MillimetersPerSecondY, 1_400, 1_500);
    }

    [Fact]
    public void StrafeKeepsUncommandedForwardDriftSubjectToDragThroughManualCommands()
    {
        using GameSession coasting = GameSessionTestFixture.Create();
        using GameSession strafing = GameSessionTestFixture.Create();
        ShipId ship = GameSessionTestFixture.Ship;
        foreach (GameSession session in new[] { coasting, strafing })
        {
            ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
            ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward));
            session.AdvanceTo(new SimulationTime(5000));
        }
        long before = NoseVelocity(Assert.Single(coasting.CaptureSnapshot().Ships));
        ExpectAccepted(coasting, new SetManualFlightInputCommand(ship, ManualFlightInput.None));
        ExpectAccepted(strafing, new SetManualFlightInputCommand(ship, ManualFlightInput.StrafeRight));

        coasting.AdvanceTo(new SimulationTime(6000));
        strafing.AdvanceTo(new SimulationTime(6000));

        GameShipSnapshot drift = Assert.Single(coasting.CaptureSnapshot().Ships);
        GameShipSnapshot strafe = Assert.Single(strafing.CaptureSnapshot().Ships);
        Assert.True(NoseVelocity(strafe) < before);
        Assert.InRange(NoseVelocity(strafe), NoseVelocity(drift) - 10, NoseVelocity(drift) + 10);
        Assert.True(strafe.Velocity.MillimetersPerSecondY < 0);
    }

    [Fact]
    public void RemovingThePilotedShipExposesItsLastPositionAndClearsControl()
    {
        using GameSession session = GameSessionTestFixture.Create();
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward));
        session.AdvanceTo(new SimulationTime(1000));
        SystemPosition? position = Assert.Single(session.CaptureSnapshot().Ships).Position;

        Assert.IsType<EntityRemovalResult.Removed>(session.RemoveEntity(new EntityRemovalRequest(
            GameSessionTestFixture.Entity, EntityRemovalReason.Destroyed, EntityCargoDisposition.DiscardCargo)));

        Assert.Null(session.ManualFlight);
        Assert.Equal(ship, session.LastManualFlightLoss?.ShipId);
        Assert.Equal(position, session.LastManualFlightLoss?.LastPosition);
        Assert.Equal("controlled-ship-destroyed", session.LastManualFlightLoss?.Reason);
    }

    [Fact]
    public void FullStopFinishesWithNoDriftAndAllowsStrafingAgain()
    {
        using GameSession session = GameSessionTestFixture.Create();
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new SetManualFlightModeCommand(ship, ManualFlightMode.Throttle));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.StrafeRight));
        session.AdvanceTo(new SimulationTime(1000));
        Assert.NotEqual(ShipVelocity.Zero, Assert.Single(session.CaptureSnapshot().Ships).Velocity);

        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.FullStop));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.None));
        session.AdvanceTo(new SimulationTime(5000));
        Assert.Equal(ShipVelocity.Zero, Assert.Single(session.CaptureSnapshot().Ships).Velocity);

        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.StrafeLeft));
        session.AdvanceTo(new SimulationTime(6000));
        Assert.NotEqual(ShipVelocity.Zero, Assert.Single(session.CaptureSnapshot().Ships).Velocity);
    }

    [Fact]
    public void SwitchPreservesControlOnRejectionAndUsesTheNewShipsThrottleRangeOnSuccess()
    {
        ShipId first = GameSessionTestFixture.Ship;
        ShipId second = new(2);
        var secondDesign = new ShipDesign(new ConstructionDesignId(2), "Slower Ship", new ConstructionRecipe([], new Work(1)),
            new Quantity(10), new ShipManeuverCapability(10_000, ManeuverAcceleration.ParseMetersPerSecondSquared("10"), null,
                ManeuverSpeed.ParseMetersPerSecond("100"), ManeuverSpeed.ParseMetersPerSecond("1000"),
                ManeuverTurnRate.ParseDegreesPerSecond("45"), new SimulationDuration(10_000)),
            sensorRadiusUnits: 10_000, pickupRangeUnits: 5_000);
        var setup = new GameSessionSetup([new StarSystem(GameSessionTestFixture.System, "Test System")],
            [new(GameSessionTestFixture.Entity, first, GameSessionTestFixture.CargoInventory, GameSessionTestFixture.Principal,
                GameSessionTestFixture.Design, GameSessionTestFixture.Position(0, 0), GameSessionTestFixture.PlayerController),
            new(new EntityId(2), second, new InventoryId(2), GameSessionTestFixture.Principal, secondDesign,
                GameSessionTestFixture.Position(1000, 0), GameSessionTestFixture.PlayerController)],
            GameSessionTestFixture.Relationships, GameSessionTestFixture.RootSeed, 256, playerCommandSource: GameSessionTestFixture.Player);
        using GameSession session = new(setup, new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(100)));
        ExpectAccepted(session, new TakeManualFlightControlCommand(first));
        ExpectAccepted(session, new SetManualFlightModeCommand(first, ManualFlightMode.Throttle));
        ExpectAccepted(session, new SetManualFlightInputCommand(first, ManualFlightInput.Forward));
        session.AdvanceTo(new SimulationTime(500));
        Assert.Equal(150_000, session.ManualFlight?.TargetVelocityMillimetersPerSecond);

        Assert.Equal(CommandResultStatus.Rejected, session.SubmitCommand(GameSessionTestFixture.Player,
            new TakeManualFlightControlCommand(new ShipId(999))).Result.Status);
        Assert.Equal(first, session.ManualFlight?.ShipId);

        var script = new CommandSource(CommandSourceKind.Script, new CommandSourceId("test-lock"));
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(script,
            new BeginScriptedOverrideCommand(second, new ActorOverrideReasonId("test-lock"), default)).Result.Status);
        Assert.Equal(CommandResultStatus.Rejected, session.SubmitCommand(GameSessionTestFixture.Player,
            new TakeManualFlightControlCommand(second)).Result.Status);
        Assert.Equal(first, session.ManualFlight?.ShipId);
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(script,
            new EndScriptedOverrideCommand(second, ScriptedOverrideReleasePolicy.CancelOutstanding, new ActorControlRevision(1))).Result.Status);

        ExpectAccepted(session, new TakeManualFlightControlCommand(second));
        session.AdvanceTo(new SimulationTime(1000));
        Assert.Equal(new ManualFlightSnapshot(second, ManualFlightMode.Throttle, 0), session.ManualFlight);
        ExpectAccepted(session, new SetManualFlightInputCommand(second, ManualFlightInput.Forward));
        session.AdvanceTo(new SimulationTime(1500));
        Assert.Equal(50_000, session.ManualFlight?.TargetVelocityMillimetersPerSecond);
    }

    [Fact]
    public void CoordinateLimitStopsAtLastLegalTimeAndKeepsThrottleControl()
    {
        const long coordinateLimit = 1L << 50;
        ShipId ship = GameSessionTestFixture.Ship;
        using GameSession session = CreateNearCoordinateLimit(coordinateLimit - 1);
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new SetManualFlightModeCommand(ship, ManualFlightMode.Throttle));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward));

        SimulationTime requested = new(2000);
        session.AdvanceTo(requested);

        ManualFlightBoundaryStop stop = Assert.IsType<ManualFlightBoundaryStop>(session.LastManualFlightBoundaryStop);
        GameShipSnapshot atLimit = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.True(stop.Time < requested);
        Assert.Equal(stop.Time, session.CurrentTime);
        Assert.Equal(stop.Position, atLimit.Position);
        Assert.Equal(coordinateLimit, stop.Position.Position.X.Units);
        Assert.Equal(ShipHeading.Zero, atLimit.Heading);
        Assert.Equal(ShipVelocity.Zero, atLimit.Velocity);
        Assert.Equal(new ManualFlightSnapshot(ship, ManualFlightMode.Throttle, 0), session.ManualFlight);

        using GameSession restored = RoundTrip(session);
        Assert.Equal(session.ManualFlight, restored.ManualFlight);
        Assert.Equal(stop.Position, Assert.Single(restored.CaptureSnapshot().Ships).Position);
        ExpectAccepted(restored, new SetManualFlightInputCommand(ship, ManualFlightInput.ReverseOrBrake));
        restored.AdvanceTo(new SimulationTime(3000));
        GameShipSnapshot afterReverse = Assert.Single(restored.CaptureSnapshot().Ships);
        Assert.True(afterReverse.Position!.Value.Position.X.Units < coordinateLimit);
    }

    [Fact]
    public void RepeatedOutwardPressAtTheExactEdgePublishesADistinctStop()
    {
        using GameSession session = CreateNearCoordinateLimit(1L << 50);
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward));
        ManualFlightBoundaryStop first = Assert.IsType<ManualFlightBoundaryStop>(session.LastManualFlightBoundaryStop);

        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward));

        ManualFlightBoundaryStop second = Assert.IsType<ManualFlightBoundaryStop>(session.LastManualFlightBoundaryStop);
        Assert.Equal(first, second);
        Assert.NotSame(first, second);
        Assert.Equal(SimulationTime.Zero, session.CurrentTime);
    }

    private static GameSession CreateNearCoordinateLimit(long x)
    {
        var setup = new GameSessionSetup([new StarSystem(GameSessionTestFixture.System, "Test System")],
            [new(GameSessionTestFixture.Entity, GameSessionTestFixture.Ship, GameSessionTestFixture.CargoInventory, GameSessionTestFixture.Principal,
                GameSessionTestFixture.Design, GameSessionTestFixture.Position(x, 0), GameSessionTestFixture.PlayerController)],
            GameSessionTestFixture.Relationships, GameSessionTestFixture.RootSeed, 256, playerCommandSource: GameSessionTestFixture.Player);
        return new GameSession(setup, new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(100)));
    }

    private static GameSession RoundTrip(GameSession session)
    {
        var limits = new SaveJsonLimits(16_777_216, 128, 65_536, 100_000);
        var metadata = new GameSessionSaveMetadata(Guid.NewGuid(), DateTimeOffset.UnixEpoch, "manual-flight");
        CheckpointResult<InertSaveDocument> encoded = SaveContentTestFixture.Encode(session, metadata, limits);
        Assert.True(encoded.IsSuccess, encoded.Failure?.Message);
        CheckpointResult<GameSession> decoded = SaveContentTestFixture.Restore(encoded.Value!, limits, session);
        Assert.True(decoded.IsSuccess, decoded.Failure?.Message);
        return decoded.Value!;
    }

    private static long NoseVelocity(GameShipSnapshot ship) => ManualFlightMotion.ForwardVelocity(
        new ShipKinematicState(ship.Position!.Value, ship.Velocity, ship.Heading));

    private static void Move(GameSession session, long x, OrderPlacement placement) => ExpectAccepted(session,
        new MoveShipCommand(GameSessionTestFixture.Ship, GameSessionTestFixture.Destination(x, 0), placement));

    private static void ExpectAccepted(GameSession session, GameplayCommand command)
    {
        CommandResult result = session.SubmitCommand(GameSessionTestFixture.Player, command).Result;
        Assert.True(result.Status == CommandResultStatus.Accepted, result.Reason);
    }
}
