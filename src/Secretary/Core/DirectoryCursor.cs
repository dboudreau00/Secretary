using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Secretary.Core;

// Reads one folder at a time without allocating per entry. Sizes come from the folder index, so no file is opened.
sealed unsafe class DirectoryCursor : IDisposable
{
  const int BufferSize = 256 * 1024;

  // Entry layouts of FILE_ID_BOTH_DIR_INFO and FILE_FULL_DIR_INFO (winbase.h). They match up to offset 68.
  const int LastWriteOffset = 24, EndOfFileOffset = 40, AllocationOffset = 48, AttributesOffset = 56, NameLengthOffset = 60,
    ReparseTagOffset = 64, FileIdOffset = 96, NameOffsetWithId = 104, NameOffsetWithoutId = 68;

  const uint NameSurrogateBit = 0x20000000;

  readonly IntPtr buffer = Marshal.AllocHGlobal(BufferSize);
  SafeFileHandle? folder;
  int infoClass;
  byte* entry;
  uint nextOffset;
  bool isBufferLoaded;

  public int Error { get; private set; }

  public bool Open(string path)
  {
    folder?.Dispose();
    entry = null;
    isBufferLoaded = false;
    Error = 0;
    infoClass = Native.FileIdBothDirectoryInfoClass;
    folder = Native.CreateFile(Native.Extended(path), Native.FileListDirectory | Native.Synchronize, Native.ShareAll,
      IntPtr.Zero, Native.OpenExisting, Native.FlagBackupSemantics, IntPtr.Zero);
    if (!folder.IsInvalid) return true;
    Error = Marshal.GetLastWin32Error();
    return false;
  }

  public bool MoveNext()
  {
    while (true)
    {
      if (isBufferLoaded && nextOffset != 0) entry += nextOffset;
      else if (!Fill()) return false;

      nextOffset = *(uint*)entry;
      if (!IsSelfOrParent) return true;
    }
  }

  bool Fill()
  {
    if (!Native.GetFileInformationByHandleEx(folder!, infoClass, buffer, BufferSize))
    {
      int error = Marshal.GetLastWin32Error();
      bool canFallBack = !isBufferLoaded && infoClass == Native.FileIdBothDirectoryInfoClass
        && error is Native.ErrorInvalidParameter or Native.ErrorInvalidLevel;
      if (canFallBack)
      {
        infoClass = Native.FileFullDirectoryInfoClass;
        return Fill();
      }
      isBufferLoaded = false;
      if (error is not (Native.ErrorNoMoreFiles or Native.ErrorFileNotFound)) Error = error;
      return false;
    }
    entry = (byte*)buffer;
    isBufferLoaded = true;
    return true;
  }

  public bool HasFileId => infoClass == Native.FileIdBothDirectoryInfoClass;
  public char* NamePointer => (char*)(entry + (HasFileId ? NameOffsetWithId : NameOffsetWithoutId));
  public int NameLength => *(int*)(entry + NameLengthOffset) / sizeof(char);
  public string Name => new(NamePointer, 0, NameLength);
  public FileAttributes Attributes => (FileAttributes)(*(uint*)(entry + AttributesOffset));
  public long LastWrite => *(long*)(entry + LastWriteOffset);
  public long Length => *(long*)(entry + EndOfFileOffset);
  public long Allocated => *(long*)(entry + AllocationOffset);
  public long FileId => HasFileId ? *(long*)(entry + FileIdOffset) : 0;
  public bool IsFolder => (Attributes & FileAttributes.Directory) != 0;

  // Junctions, symbolic links and mount points. Cloud placeholders are reparse points too, but not links.
  public bool IsLink => (Attributes & FileAttributes.ReparsePoint) != 0
    && (*(uint*)(entry + ReparseTagOffset) & NameSurrogateBit) != 0;

  bool IsSelfOrParent
  {
    get
    {
      int length = NameLength;
      char* name = NamePointer;
      return length <= 2 && name[0] == '.' && (length == 1 || name[1] == '.');
    }
  }

  public void Dispose()
  {
    folder?.Dispose();
    Marshal.FreeHGlobal(buffer);
  }
}
