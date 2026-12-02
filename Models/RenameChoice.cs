namespace AXamlIDE.Models;

/// <summary>The answer to Confirm Rename (see IDialogService.ConfirmRenameAsync).</summary>
public enum RenameChoice
{
    Cancel,
    Rename,

    /// <summary>Rename, and rename the file named after the type too (the dialog's ticked check box).</summary>
    RenameWithFile
}
