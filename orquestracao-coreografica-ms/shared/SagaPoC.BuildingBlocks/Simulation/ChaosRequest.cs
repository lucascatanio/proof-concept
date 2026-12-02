namespace SagaPoC.BuildingBlocks.Simulation;

public sealed record ChaosRequest(int FailNext = 0, bool Outage = false);
