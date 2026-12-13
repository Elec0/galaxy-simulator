# SimSharp freight disruption evaluation

[Library evaluation](faction-planning-library-evaluation.md) · [TASK-134](../task-list.md#task-134) · [Experiment](../../benchmarks/experiments/simsharp-freight-disruption/Program.cs)

SimSharp is useful for small offline models of queues and delays. The
existing Galaxy Command transport subsystem can already run this
disruption and exercise the rules that govern real cargo. SimSharp adds
a convenient queue and built-in monitoring. A separate model still
needs to reproduce any Galaxy Command rules that influence the answer.

## Paired freight scenario

Two freighters load four units each at 0 ms, depart at 10 ms, and reach
an eight-unit destination at 30 ms. Unloading takes 10 ms. In the
disrupted cases, eight units of blocking material fill the destination
at 20 ms, after departure. The fixture frees four units at a time. The
event times are synthetic simulation milliseconds, used to make outcomes
easy to inspect.

The [native runner](../../benchmarks/experiments/simsharp-freight-disruption/NativeFreight.cs)
uses Galaxy Command's transport board, inventories, ship registry,
transport reconciliation, and event agenda. It uses a fixed route and
injects the blocking material and its removal as fixture actions. It
checks freight conservation and destination reservations after each
observed transport transition.

The [SimSharp runner](../../benchmarks/experiments/simsharp-freight-disruption/SimSharpFreight.cs)
uses the MIT-licensed SimSharp 3.4.2 package in the standalone experiment.
Each voyage is a process that requests space in one shared container
on arrival. The request waits until space is available. The fixture
tracks blockers, reserved space, cargo aboard, and delivered cargo
separately. A space claim remains occupied after delivery.
[SimSharp package](https://www.nuget.org/packages/SimSharp/3.4.2) · [License](https://github.com/heal-research/SimSharp/blob/master/LICENSE.txt)

## Results

Both runners returned the same arrival, unload, and delivery times,
final cargo and reservations, and peak waiting count in each case.

| Case | Ship 1 / ship 2 completion | Delivered / aboard | Reserved at horizon | Total waiting |
| --- | --- | ---: | ---: | ---: |
| No disruption | 40 / 40 ms | 8 / 0 units | 0 | 0 ship-ms |
| Space freed at 50 and 90 ms | 60 / 100 ms | 8 / 0 units | 0 | 80 ship-ms |
| Space freed at 50 ms only | 60 ms / waiting | 4 / 4 units | 0 | 100 ship-ms |
| Space stays blocked through 110 ms | Waiting / waiting | 0 / 8 units | 0 | 160 ship-ms |
| Observe at 55 ms during unloading | Unloading / waiting | 0 / 8 units | 4 units | 45 ship-ms |

Total waiting measures the area under the queue length, including
freighters still waiting when the experiment ends. SimSharp reports
this with a time-series monitor. The native runner derives the same
measure from arrival, unload start, and the observation horizon.

The matched comparison starts ship 1 before ship 2. Reversing the
SimSharp process starts reverses which ship unloads first after the two
simultaneous arrivals. The totals remain the same. Galaxy Command's
[transport commit tests](../../tests/GalaxyCommand.Simulation.Tests/Economy/Transport/TransportOrchestrationTests.cs)
exercise stable ship-ID order when both ships retry against newly freed
capacity. A SimSharp model that needs the same assignment identity should
explicitly encode that priority.

## Fit for future experiments

| Question | SimSharp | Galaxy Command |
| --- | --- | --- |
| How long is a queue under different delays? | Process yields and a built-in time-series monitor make the isolated queue easy to vary and observe. | The same fixture can vary the release schedule. Wait times come from transport transitions. |
| Does game freight keep its reservations and cargo? | The offline fixture models those distinctions explicitly. | The existing inventory and transport owners already enforce them. Targeted [native tests](../../tests/GalaxyCommand.Simulation.Tests/Economy/Transport/TransportTests.cs) also exercise cancellation and retained cargo, and [checkpoint tests](../../tests/GalaxyCommand.Simulation.Tests/Economy/Transport/TransportCheckpointTests.cs) cover restoring an unloading job and its reservation. |
| Can this establish route-closure behavior in the game? | An offline scenario can explore assumed route-closure rules. | This experiment covers destination capacity. Mutable connector availability and access remain in `TASK-030`. |

The owner selected the existing simulation for freight testing and
deferred SimSharp. SimSharp may be revisited for an offline queue or
delay study where the model can stay small. The comparison exercised
transport subsystems and fixed-timing fixtures. It did not measure
whole-game performance, connector closure, or a save and restore of
this specific scenario.

## Reproduce

Run from the repository root with the .NET 10 SDK.

```sh
dotnet run --project benchmarks/experiments/simsharp-freight-disruption/SimSharpFreightDisruption.csproj --configuration Release
```

The two process runs produced the same output and digest
`B137C6E455C34349C8B6BD84BE1A5B6C0E124F6DFD6EC35ABDF1CAD52CDFAE32`.
