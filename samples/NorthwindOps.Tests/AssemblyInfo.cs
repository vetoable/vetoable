// The demo tests start whole apps, and one of them sets VETOABLE_INIT, which is process-wide: an app started by another
// class at the same time sees it, writes the init file and stops itself (found when renaming a class changed the order).
// The demo's tests are few and fast, so they run one at a time.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
