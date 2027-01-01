// Fixed-duration disposable process. No window, network, file I/O, telemetry or benchmark.
if (args is not ["--synthetic-worker-observation"]) return 2;
System.Threading.Thread.Sleep(19_000);return 0;
