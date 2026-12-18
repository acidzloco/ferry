using Avalonia.Controls;
using Ferry.App.ViewModels;

namespace Ferry.Mobile.Views;

/// <summary>One card per site: Browse for every site, Screen for PCs and "Other" hosts (never PS5).</summary>
public partial class SitesView : UserControl
{
    public SitesView() => InitializeComponent();

    /// <summary>A card's ⋮ menu is about to show: give its items the page's Edit/Delete commands (the item's own
    /// DataContext, the card's row, is the parameter).</summary>
    private void OnCardMenuOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout menu || DataContext is not SitesViewModel page) return;
        foreach (var item in menu.Items.OfType<MenuItem>())
            item.Command = (item.Tag as string) switch
            {
                "edit" => page.EditCommand,
                "delete" => page.DeleteCommand,
                _ => item.Command,
            };
    }
}
