@{
    # Same-name upgrade of Libris v0.1: panel, registration file and data
    # paths are unchanged, so the user sees the same Libris panel.
    Product          = 'Libris'
    PanelName        = 'Libris'
    Version          = '0.2.0'
    RuntimeRevision  = 'pcb5'
    Architecture     = 'x64'
    # Runtime layout (host/README.md): <AD System>\Libris\0.2.0-pcb5\
    RuntimeRoot      = 'Libris'
    RuntimeDirectory = '0.2.0-pcb5'
    InsFile          = 'Libris.ins'
    # Frozen host ABI file names (LibrarySearch wording is kept on
    # purpose): the thin host and shared core sit in the AD System
    # folder, exactly as in v0.1; Libris.ins names the host DLL only.
    HostDllPattern   = 'LibrarySearch-0.2.0-AD*.dll'
    CoreDllPattern   = 'LibrarySearch.Core-0.2.0*.dll'
    # Data paths intentionally unchanged from Libris v0.1 so existing
    # libraries, settings and logs keep working after the upgrade.
    DataDirectory    = 'Documents\Libris'
    ProfileDirectory = '%LOCALAPPDATA%\Libris'
}
