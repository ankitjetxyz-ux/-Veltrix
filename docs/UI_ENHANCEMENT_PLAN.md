# UI Enhancement Plan - Shadcn Integration

## Overview
Redesign the entire UI using Shadcn UI components for a modern, macOS-oriented appearance while maintaining full functionality. The current UI is basic and needs a complete visual overhaul.

## Key Changes

### 1. Dependencies to Add
```xml
<!-- In Veltrix.UI.csproj -->
<PackageReference Include="CommunityToolkit.Mvvm" Version="8.2.2" />
<PackageReference Include="LiveChartsCore.SkiaSharpView.WinUI" Version="2.0.0-rc4.5" />
<PackageReference Include="SkiaSharp.Views.WinUI" Version="2.88.8" />

<!-- Shadcn UI dependencies -->
<PackageReference Include="Microsoft.Xaml.Behaviors.WinUI" Version="2.0.2" />
```

### 2. Color Palette (macOS-Oriented)
```xml
<!-- Resources/Colors.xaml -->
<Color x:Key="BackgroundPrimary">#000000</Color>
<Color x:Key="BackgroundSecondary">#111111</Color>
<Color x:Key="BackgroundTertiary">#1A1A1A</Color>
<Color x:Key="SurfacePrimary">#000000</Color>
<Color x:Key="SurfaceSecondary">#151515</Color>
<Color x:Key="SurfaceTertiary">#202020</Color>
<Color x:Key="BorderPrimary">#3F3F46</Color>
<Color x:Key="BorderSecondary">#2D2D2D</Color>
<Color x:Key="TextPrimary">#F5F5F5</Color>
<Color x:Key="TextSecondary">#8C8C92</Color>
<Color x:Key="TextTertiary">#5A5A5F</Color>
<Color x:Key="Accent">#007AFF</Color>
<Color x:Key="AccentHover">#0096FF</Color>
<Color x:Key="Success">#30C879</Color>
<Color x:Key="Warning">#FF9F0A</Color>
<Color x:Key="Error">#FF453A</Color>
```

### 3. Component Library (Shadcn-inspired Styles)
Create `src/Veltrix.UI/Styles/ShadcnStyles.xaml`:
- Card components with proper shadows
- Button variants (primary, secondary, destructive, outline)
- Text field components
- Segmented control
- Popover/modal components
- Tab bar component

### 3. Page Redesign

#### **Dashboard Page** (Primary Focus)
- Top bar with app name and automation toggle
- Activity status card with large typography
- System metrics in a grid format
- Quick action buttons with icons
- Recent activity card with proper spacing
- Search/filter functionality

#### **Settings Page**
- Organized sections with proper headers
- Form controls with validations
- Toggle switches for boolean options
- Dropdowns for activity-specific settings
- Save/reset buttons with proper feedback

#### **Activity History Page**
- Filter controls at top
- Data table with proper columns
- Pagination or infinite scroll
- Empty state handling

#### **Telemetry Page**
- Live chart with proper axes
- Time range selector
- Data export/download button
- Real-time update indicator

## 4. Implementation Phases

### Phase 1: Foundation (Week 1)
- [ ] Add Shadcn dependencies
- [ ] Create color palette
- [ ] Implement base styles (cards, buttons, inputs)
- [ ] Refactor App.xaml and MainWindow.xaml

### Phase 2: Core Pages (Week 2-3)
- [ ] Redesign DashboardPage with Shadcn components
- [ ] Redesign SettingsPage with form controls
- [ ] Redesign ActivityHistoryPage with data table
- [ ] Redesign TelemetryPage with charts

### Phase 3: Interactivity (Week 4)
- [ ] Implement button click handlers
- [ ] Add form validation
- [ ] Implement IPC communication handlers
- [ ] Add tooltips and helpers
- [ ] Test all interactions

### Phase 4: Polish (Week 5)
- [ ] Accessibility review
- [ ] Dark/light theme support
- [ ] Animation refinements
- [ ] Final testing

## 5. Code Structure Changes

### New Files to Create
- `src/Veltrix.UI/Styles/ShadcnStyles.xaml`
- `src/Veltrix.UI/Styles/ShadcnColors.xaml`
- `src/Veltrix.UI/Styles/ShadcnTypography.xaml`
- `src/Veltrix.UI/Styles/ShadcnSpacing.xaml`

### Files to Modify
- `src/Veltrix.UI/App.xaml` - Add resource dictionaries
- `src/Veltrix.UI/App.xaml.cs` - Initialize Shadcn components
- `src/Veltrix.UI/Views/MainWindow.xaml` - Top-level shell
- `src/Veltrix.UI/Views/DashboardPage.xaml` - Main interface
- `src/Veltrix.UI/Views/SettingsPage.xaml` - Configuration
- `src/Veltrix.UI/Views/ActivityPage.xaml` - History
- `src/Veltrix.UI/Views/TelemetryPage.xaml` - Charts
- `src/Veltrix.UI/ViewModels/*.cs` - Update bindings

### Style Resources to Consolidate
- `src/Veltrix.UI/Styles/Colors.xaml` - Replace with Shadcn palette
- `src/Veltrix.UI/Styles/CommonStyles.xaml` - Replace with component styles
- `src/Veltrix.UI/Converters.xaml` - Keep converters, update bindings
- `src/Veltrix.UI/Converters.cs` - Keep as-is, bindings update

## 6. Shadcn Component Reference

### Card Component Pattern
```xml
<Border CornerRadius="8" Background="{ThemeResource SurfaceSecondary}" 
        Shadow="0 1px 2px 0 rgba(0, 0, 0, 0.1), 0 1px 1px 0 rgba(0, 0, 0, 0.06), 0 2px 5px 0 rgba(0, 0, 0, 0.05)}">
    <!-- Content -->
</Border>
```

### Button Variants
```xml
<!-- Primary -->
<Button Content="Save" 
        Background="{ThemeResource AccentForegroundBrush}" 
        Foreground="{ThemeResource BackgroundColorBrush}" />

<!-- Secondary -->
<Button Content="Cancel" 
        Background="Transparent" 
        BorderBrush="{ThemeResource BorderPrimary}" 
        Foreground="{ThemeResource TextPrimary}" />

<!-- Destructive -->
<Button Content="Delete" 
        Background="{ThemeResource ErrorBackgroundBrush}" 
        Foreground="{ThemeResource OnErrorBackgroundBrush}" />
```

### Input Field
```xml
<TextBox PlaceholderText="Enter value"
         PlaceholderForeground="{ThemeResource TextTertiaryColor}"
         Background="{ThemeResource SurfaceTertiaryColor}"
         Foreground="{ThemeResource TextPrimaryColor}" />
```

## 7. Testing Strategy

### Visual Regression
- [ ] Verify all pages render correctly
- [ ] Check responsive behavior
- [ ] Test dark/light theme transition

### Functional Testing
- [ ] All buttons clickable and perform actions
- [ ] Form validations work correctly
- [ ] IPC communication functional
- [ ] All activity types detectable
- [ ] Safety constraints working

### Accessibility
- [ ] Color contrast ratio > 4.5:1
- [ ] Keyboard navigation functional
- [ ] Screen reader compatible
- - [ ] Focus indicators visible

## 8. Timeline Estimate
- **Total Duration**: 3-4 weeks
- **Phase 1 (Foundation)**: 5-7 days
- **Phase 2 (Core Pages)**: 8-10 days
- **Phase 3 (Interactivity)**: 6-8 days
- **Phase 4 (Polish)**: 3-5 days

## 9. Risks & Mitigations

### Risks
1. **Shadcn component compatibility** with WinUI 3
   - Mitigation: Test thoroughly, use wrapper components if needed

2. **Breaking changes to bindings**
   - Mitigation: Keep old converters, update bindings incrementally

3. **Performance impact** of new components
   - Mitigation: Profile after implementation, optimize if needed

4. **Accessibility compliance**
   - Mitigation: Use built-in Shadcn accessibility, audit with tools

### Mitigations
- Start with core pages (Dashboard + Settings)
- Keep old UI as fallback until new UI is stable
- Test on target hardware (Windows 10/11 devices)
- Use automated visual regression testing

---
**Priority**: High - UI is the primary user interaction point
**Depends On**: Shadcn UI package compatibility verification
**Blocks**: None (can work in parallel with backend verification)