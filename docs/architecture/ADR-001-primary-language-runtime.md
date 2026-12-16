# ADR-001: Primary Language and Runtime Selection

## Status
Accepted

## Context
The project needs a primary programming language and runtime for building a Windows desktop application with background service capabilities. Key requirements include:
- Native Windows API access
- Good performance for system monitoring
- Mature ecosystem for system-level programming
- Strong typing for safety-critical code
- Good tooling and IDE support

## Decision
**C# with .NET (targeting .NET 8 or later)** as the primary language and runtime.

### Rationale
1. **Native Windows Integration** — C#/.NET has first-class support for Windows APIs via P/Invoke, COM interop, and WinRT projections
2. **WinUI 3 Support** — Native support for the chosen UI framework
3. **Worker Services** — Built-in support for background services via `Microsoft.Extensions.Hosting`
4. **Performance** — .NET 8+ offers competitive performance with AOT compilation options
5. **Safety** — Strong typing, nullable reference types, and memory safety reduce system-level bugs
6. **Ecosystem** — Rich NuGet ecosystem for logging, configuration, DI, testing
7. **Team Familiarity** — Widely known in Windows development community

## Consequences

### Positive
- Direct access to Windows APIs without middleware layers
- Excellent WinUI 3 integration
- Mature background service patterns
- Strong tooling (Visual Studio, VS Code, Rider)
- Good testability with xUnit/NUnit

### Negative
- Windows-only (by design, this is a Windows utility)
- Larger deployment size than native C++
- Requires .NET runtime (can use self-contained deployment)

### Neutral
- Learning curve for developers new to .NET
- P/Invoke requires careful marshaling for complex APIs

## Alternatives Considered
1. **C++/WinRT** — More complex, manual memory management, slower development
2. **Rust** — Excellent safety/performance but smaller Windows ecosystem, steeper learning curve
3. **Python** — Too slow for continuous monitoring, deployment complexity
4. **Electron/TypeScript** — High resource usage, poor system-level access

## References
- [.NET Documentation](https://docs.microsoft.com/dotnet)
- [WinUI 3 Documentation](https://docs.microsoft.com/windows/apps/winui/winui3/)
- Related: ADR-002 (UI Framework), ADR-003 (Background Service)