using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

public sealed class InstallerDatabase : IDisposable
{
    private readonly uint database;

    public InstallerDatabase(string path, bool readOnly = false)
    {
        Check(MsiOpenDatabase(path, readOnly ? IntPtr.Zero : new IntPtr(3), out database),
            readOnly ? "Open MSI" : "Create MSI");
    }

    public void Import(string folder, string file) =>
        Check(MsiDatabaseImport(database, folder, file), "Import " + file);

    public void Embed(string name, string path)
    {
        Check(MsiDatabaseOpenView(database, "INSERT INTO `_Streams` (`Name`, `Data`) VALUES (?, ?)", out var view),
            "Open cabinet stream");
        var record = MsiCreateRecord(2);
        try
        {
            Check(MsiRecordSetString(record, 1, name), "Set stream name");
            Check(MsiRecordSetStream(record, 2, path), "Read cabinet");
            Check(MsiViewExecute(view, record), "Embed cabinet");
        }
        finally
        {
            MsiCloseHandle(record);
            MsiCloseHandle(view);
        }
    }

    public void Commit() => Check(MsiDatabaseCommit(database), "Commit MSI");

    public void ExtractCabinet(string path)
    {
        Check(MsiDatabaseOpenView(database, "SELECT `Data` FROM `_Streams` WHERE `Name` = 'NodePilot.cab'", out var view),
            "Open embedded cabinet");
        try
        {
            Check(MsiViewExecute(view, 0), "Read embedded cabinet");
            Check(MsiViewFetch(view, out var record), "Fetch cabinet stream");
            try
            {
                using var output = File.Create(path);
                var buffer = new byte[16384];
                while (true)
                {
                    var count = (uint)buffer.Length;
                    Check(MsiRecordReadStream(record, 1, buffer, ref count), "Extract cabinet stream");
                    if (count == 0) break;
                    output.Write(buffer, 0, (int)count);
                }
            }
            finally { MsiCloseHandle(record); }
        }
        finally { MsiCloseHandle(view); }
    }

    public void Dispose() => MsiCloseHandle(database);

    private static void Check(uint error, string operation)
    {
        if (error != 0) throw new Win32Exception((int)error, $"{operation} failed (Windows Installer {error}).");
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiOpenDatabase(string path, IntPtr mode, out uint database);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiDatabaseImport(uint database, string folder, string file);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiDatabaseOpenView(uint database, string query, out uint view);
    [DllImport("msi.dll")]
    private static extern uint MsiCreateRecord(uint fields);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiRecordSetString(uint record, uint field, string value);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiRecordSetStream(uint record, uint field, string path);
    [DllImport("msi.dll")]
    private static extern uint MsiViewExecute(uint view, uint record);
    [DllImport("msi.dll")]
    private static extern uint MsiViewFetch(uint view, out uint record);
    [DllImport("msi.dll")]
    private static extern uint MsiRecordReadStream(uint record, uint field, [Out] byte[] buffer, ref uint count);
    [DllImport("msi.dll")]
    private static extern uint MsiDatabaseCommit(uint database);
    [DllImport("msi.dll")]
    private static extern uint MsiCloseHandle(uint handle);
}
