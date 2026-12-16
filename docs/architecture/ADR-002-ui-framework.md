# ADR-002: UI Framework Selection (WinUI 3)

## Status
Accepted

## Context
The project needs a modern, native Windows UI framework for the desktop dashboard application. Requirements include:
- Native Windows 10/11 look and feel
- Good performance for real-time system monitoring displays
- Access to latest Windows UI controls (Fluent Design)
- Support for packaging as MSIX/AppX
- Long-term Microsoft support

## Decision
**WinUI 3** as the UI framework for the desktop application.

### Rationale
1. **Native Windows UI** — Built on Windows UI Library, uses same controls as Windows Shell
2. **Fluent Design** — Built-in Fluent Design System support
3. **Performance** — Compiled XAML, DirectX-backed rendering
4. **Packaging** — First-class MSIX support for distribution
5. **Future-proof** — Microsoft's recommended UI stack for Windows apps
6. **C#/.NET Integration** — Native support with x:Bind, MVVM patterns
7. **Accessibility** — Built-in narrator, high contrast, scaling support

## Consequences

### Positive
- Modern, consistent Windows 11 appearance
- Hardware-accelerated rendering for smooth charts/graphs
- Single binary deployment via MSIX
- Access to latest Windows controls (NavigationView, TeachingTip, etc.)

### Negative
- Windows 10 1809+ minimum (acceptable for target audience)
- Smaller community than WPF/WinForms
- Some controls still maturing

### Neutral
- Migration path from UWP/WinUI 2 exists but not needed (greenfield)
- XAML learning curve for non-WPF developers

## Alternatives Considered
1. **WPF** — Mature but legacy, no Fluent Design, no MSIX-first
2. **WinForms** — Legacy, no modern styling, high-DPI issues
3. **Electron/React** — High memory, not native, poor system integration
4. **MAUI** — Mobile-focused, desktop support still maturing

## References
- [WinUI 3 Documentation](https://docs.microsoft.com/windows/apps/winui/winui3/)
- [Windows App SDK](https://docs.microsoft.com/windows/apps/windows-app-sdk/)
- Related: ADR-001 (Language/Runtime), ADR-003 (Background Service)