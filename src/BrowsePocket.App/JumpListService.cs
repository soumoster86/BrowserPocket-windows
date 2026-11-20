using System.Runtime.InteropServices;
using BrowsePocket.Browser;
using Windows.UI.StartScreen;

namespace BrowsePocket.App;

/// <summary>
/// The taskbar jump list and the Start tile's right-click menu (W-08, FR-35): New tab, New window
/// and New private window. Windows runs the app with the item's arguments, which App reads as a
/// <see cref="LaunchAction"/>. Jump lists belong to an app's package identity, so an unpackaged
/// development build has none.
/// </summary>
public static class JumpListService
{
    public static async Task UpdateAsync()
    {
        if (!DefaultBrowserService.IsPackaged) return;
        try
        {
            if (!JumpList.IsSupported()) return;
            var list = await JumpList.LoadCurrentAsync();
            list.SystemGroupKind = JumpListSystemGroupKind.None;
            list.Items.Clear();
            Add(list, "New tab", LaunchActions.NewTabArgument);
            Add(list, "New window", "--new-window");
            Add(list, "New private window", LaunchActions.PrivateArgument);
            await list.SaveAsync();
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            Engine.Log($"Jump list not updated: {e.Message}");
        }
    }

    private static void Add(JumpList list, string name, string arguments)
    {
        var item = JumpListItem.CreateWithArguments(arguments, name);
        item.GroupName = "";
        list.Items.Add(item);
    }
}
