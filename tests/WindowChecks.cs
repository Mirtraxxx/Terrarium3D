namespace Terrarium3D.Tests;

public static class WindowChecks
{
    // Same member names and visibility as Cheat Sheet 0.7.8.1.
    private class UIView { public bool Visible { get; set; } }
    private class UISlideWindow : UIView { internal bool hidden; }
    private sealed class ItemBrowser : UISlideWindow { }
    private sealed class Sheet
    {
        internal ItemBrowser itemBrowser;
        internal ItemBrowser npcBrowser = new();
    }

    public static void CheatSheet()
    {
        var sheet = new Sheet();
        Checks.Assert(!ModWindows3D.AnyShown(sheet), "windows not created yet or never opened count as open");
        sheet.itemBrowser = new ItemBrowser { Visible = true };
        Checks.Assert(ModWindows3D.AnyShown(sheet), "the open item browser does not count as open");
        sheet.itemBrowser.hidden = true;
        Checks.Assert(!ModWindows3D.AnyShown(sheet), "the item browser still counts as open while it slides away");
    }
}
