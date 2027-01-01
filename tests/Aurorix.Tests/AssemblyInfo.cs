using Xunit;

// WinForms, GDI+, and Skia-backed tests share process-wide native resources.
// Run the unit suite serially to avoid cross-test UI/resource contention on CI.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
