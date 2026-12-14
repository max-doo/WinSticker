#if WINSTICKER_NATIVE_AOT
namespace WinSticker.ViewModels;

// TodoWidgetContent intentionally keeps its existing runtime Binding surface.
// NativeAOT therefore needs generated custom-property providers for the five
// data-context types used by the task, detail, step, and calendar surfaces.
[WinRT.GeneratedBindableCustomProperty]
public partial class TodoWidgetViewModel
{
}

[WinRT.GeneratedBindableCustomProperty]
public partial class TodoItemViewModel
{
}

[WinRT.GeneratedBindableCustomProperty]
public partial class TodoStepViewModel
{
}

[WinRT.GeneratedBindableCustomProperty]
public partial class TodoCalendarViewModel
{
}

[WinRT.GeneratedBindableCustomProperty]
public partial class TodoCalendarDayCell
{
}
#endif
