internal sealed record FreightScenario(string Name, int? BlockAt, int? FirstClearAt, int? SecondClearAt, int Through = 110);

internal readonly record struct Shipment(int Ship, int Arrival, int? BeginUnload, int? Completion);

internal sealed record FreightResult(
    Shipment[] Shipments, int Delivered, int BlockingUnits, int CargoAboard, int ReservedCapacity, int PeakWaiting);
