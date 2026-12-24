# Scarlett's unit tests

They exist so that a mistake made tomorrow turns the build red, with a message that says what broke. The number of tests
isn't the goal.

```
dotnet test Scarlett.Tests/Scarlett.Tests.csproj --configuration Release
```

A minute or two with the build; the tests themselves take well under one. The [Build workflow](../.github/workflows/build.yml) runs them on every pull
request and every push to `main`.

## The rule

**A bug fix comes with a test that fails without the fix.** Write the test, undo the fix, see it fail, put the fix back.
A test nobody has seen fail may not be able to.

## What can be tested here

The project doesn't reference the app, because WinUI can't load in a test run. It compiles chosen source files itself:

```xml
<Compile Include="../Scarlett/Services/HomeHoldRules.cs" Link="Services/HomeHoldRules.cs" />
```

A file can be added when it uses nothing from `Microsoft.UI`, `Windows.*` or a service that does. If the build then
complains about a missing type, add that type's file too, or pass the value in instead of reading it from a service.

Code in a page, a surface or a service that talks to Windows isn't seen by any test. So keep decisions out of it: put them
in a small class next to it, usually named `…Rules`, that takes facts and gives an answer. The page then only asks and
does. `HomeHoldRules`, `RefreshPaceRules` and `IdleSleepRules` are examples.

## Where a new test goes

- One file per class or feature, named after it: `HomeHoldRulesTests.cs`. Add to the file that's there before making one.
- The name says what a player would notice: `TheGameIsHeldWithScarlettInFront`, not `TestHold2`.
- Lines for new source files go in `Scarlett.Tests.csproj`, next to related files or in a new group with a comment.
  Not at the end: two branches that both add there conflict.
- Sample files go in `Fixtures/`.

## What makes a test worth having

- It writes down the expected answer. A test that works it out with the code's own formula or constant agrees with any
  mistake made there.
- It uses the real class. A copy of a class in the tests keeps passing when the real one changes.
- It reads source code as text only as a last resort: that breaks on a rename and misses the actual mistake.
- It covers the edges: zero, null, empty, just under and just over a limit, a damaged or missing file, a service that
  doesn't answer, being stopped halfway.
- It doesn't depend on the clock, the order tests run in, the computer's language or its speed. Pass the time in. Check
  that things happen in the right order, not that they are quick.
- Numbers and dates the player reads follow the PC ("45.7 GB", "45,7 GB"): wrap a test that expects one in
  `RegionalSettings.With("en-US", …)`.
- It never touches the network, the registry, a real device, an account, or files outside a temporary folder it deletes.
- A new deletion of a whole folder, and any removal in a script that runs as administrator, fails the tests until it is
  reviewed and listed (`AppDeletionTests`, `ElevatedScriptDeletionTests`; the message says how). Run a script only through
  `HarmlessScript`, which keeps it in the test's folder: GitHub runs the tests as administrator.
- It never returns early to pass. A test that needs Windows is a `[FactOnWindows]`, which shows as
  skipped elsewhere.

Test classes run side by side on the thread pool; the tests within one class run one after another. Classes that change the
same static state go in one `[Collection]`, as in `ThemePreviewGateTests.cs`. In an `async` test, `await`; don't block with
`.Result`, `.Wait()` or `Thread.Sleep`.

## When a test fails

Find out which is wrong, the code or the test, before changing either. If the behaviour was changed on purpose, change the
test in the same commit and say so. A test that fails now and then has a cause: find it. A longer timeout or a second try
only hides it.
