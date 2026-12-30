using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ModOrganizer.Core.Scanning;

/// <summary>
/// Tells a spinning disk from a solid-state one, so the scanner can decide how many
/// archives to read at the same time.
///
/// It matters more than it sounds. Hashing reads whole archives end to end. On an SSD
/// a dozen of those at once is the fastest thing you can ask for; on a 7200rpm drive
/// the head spends its life seeking between the streams and aggregate throughput drops
/// to roughly a tenth of what a single sequential reader would get.
/// </summary>
internal static class StorageProbe
{
    private const int IoctlStorageQueryProperty = 0x2D1400;
    private const int StorageDeviceSeekPenaltyProperty = 7;
    private const int PropertyStandardQuery = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct StoragePropertyQuery
    {
        public int PropertyId;
        public int QueryType;
        public byte AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceSeekPenaltyDescriptor
    {
        public uint Version;
        public uint Size;
        [MarshalAs(UnmanagedType.U1)] public bool IncursSeekPenalty;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, int dwIoControlCode,
        ref StoragePropertyQuery lpInBuffer, int nInBufferSize,
        ref DeviceSeekPenaltyDescriptor lpOutBuffer, int nOutBufferSize,
        out int lpBytesReturned, IntPtr lpOverlapped);

    /// <summary>
    /// How many files to read in parallel when hashing whatever lives under
    /// <paramref name="path"/>.
    ///
    /// A local disk only gets several readers once it has said it is solid state. Silence
    /// counts against it: plenty of controllers refuse the question, and reading one file
    /// at a time costs an SSD almost nothing - these are forty-megabyte archives, long
    /// enough that a single stream saturates the device - while it is the difference
    /// between ten and a hundred and fifty megabytes a second on a spinning disk.
    ///
    /// A network share is the opposite case: there the win comes from having several
    /// requests in flight at once, so it always gets the wide setting.
    /// </summary>
    public static int ReadParallelism(string? path)
    {
        // More than eight readers buys nothing: hashing is bound by the disk, not the CPU.
        var many = Math.Clamp(Environment.ProcessorCount, 2, 8);

        return DriveTypeOf(path) switch
        {
            DriveType.Fixed => HasSeekPenalty(path) == false ? many : 1,
            _ => many
        };
    }

    private static DriveType DriveTypeOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return DriveType.Unknown;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (root is not { Length: >= 2 } || root[1] != ':') return DriveType.Network;
            return new DriveInfo(root).DriveType;
        }
        catch { return DriveType.Unknown; }
    }

    /// <summary>
    /// True for a spinning disk, false for solid state, null when the device will not say -
    /// a network share, a virtual disk, or a driver that does not answer the query.
    /// </summary>
    public static bool? HasSeekPenalty(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        string? root;
        try { root = Path.GetPathRoot(Path.GetFullPath(path)); }
        catch { return null; }

        // Only a plain drive letter can be opened as \\.\X: - UNC paths cannot.
        if (root is not { Length: >= 2 } || root[1] != ':') return null;
        var drive = char.ToUpperInvariant(root[0]);
        if (drive is < 'A' or > 'Z') return null;

        try
        {
            // Zero desired access asks for metadata only, which needs no administrator.
            using var handle = CreateFileW($@"\\.\{drive}:", 0, 0x00000003, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle.IsInvalid) return null;

            var query = new StoragePropertyQuery
            {
                PropertyId = StorageDeviceSeekPenaltyProperty,
                QueryType = PropertyStandardQuery,
                AdditionalParameters = 0
            };
            var descriptor = new DeviceSeekPenaltyDescriptor();

            var ok = DeviceIoControl(
                handle, IoctlStorageQueryProperty,
                ref query, Marshal.SizeOf<StoragePropertyQuery>(),
                ref descriptor, Marshal.SizeOf<DeviceSeekPenaltyDescriptor>(),
                out _, IntPtr.Zero);

            return ok ? descriptor.IncursSeekPenalty : null;
        }
        catch { return null; }
    }
}
