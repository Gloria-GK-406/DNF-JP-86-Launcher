// 系统原生的选择窗口：网页拿不到本地路径，由本机服务调起，返回选中的路径。
//   Windows：PowerShell + 资源管理器样式的选择框（IFileOpenDialog / OpenFileDialog），挂在一个置顶的隐藏窗口下，
//            免得弹在浏览器后面。参数经标准输入传入，结果以 UTF-8 输出。
//   macOS：osascript 的 choose folder / choose file。
//   其他平台：有 zenity 就用，没有就返回 unsupported，页面改为手动输入路径。

import { spawn } from 'node:child_process';

const WINDOWS_SCRIPT = String.raw`
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
# 请求以 base64 传入：标准输入按系统代码页（如 GBK）解码，直接传 UTF-8 中文会被读坏。
$req = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String([Console]::In.ReadToEnd().Trim())) | ConvertFrom-Json
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ReleaseWebFolderPicker {
  [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] class FileOpenDialogRcw {}
  [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IFileDialog {
    [PreserveSig] int Show(IntPtr parent);
    void SetFileTypes(uint count, IntPtr types);
    void SetFileTypeIndex(uint index);
    void GetFileTypeIndex(out uint index);
    void Advise(IntPtr events, out uint cookie);
    void Unadvise(uint cookie);
    void SetOptions(uint options);
    void GetOptions(out uint options);
    void SetDefaultFolder(IShellItem item);
    void SetFolder(IShellItem item);
    void GetFolder(out IShellItem item);
    void GetCurrentSelection(out IShellItem item);
    void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
    void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
    void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
    void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
    void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
    void GetResult(out IShellItem item);
  }
  [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IShellItem {
    void BindToHandler(IntPtr bindContext, ref Guid handler, ref Guid iid, out IntPtr result);
    void GetParent(out IShellItem parent);
    void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
  }
  [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
  static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, out IShellItem item);

  public static string Pick(IntPtr owner, string title, string initial) {
    var dialog = (IFileDialog)new FileOpenDialogRcw();
    dialog.SetOptions(0x20 | 0x40); // FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM
    dialog.SetTitle(title);
    if (!string.IsNullOrEmpty(initial) && System.IO.Directory.Exists(initial)) {
      var iid = typeof(IShellItem).GUID;
      IShellItem folder;
      SHCreateItemFromParsingName(initial, IntPtr.Zero, ref iid, out folder);
      dialog.SetFolder(folder);
    }
    if (dialog.Show(owner) != 0) return null;
    IShellItem result;
    dialog.GetResult(out result);
    string path;
    result.GetDisplayName(0x80058000, out path); // SIGDN_FILESYSPATH
    return path;
  }
}
'@
if ($req.kind -eq 'check') { [Console]::Out.Write('ok'); exit 0 }
$owner = New-Object System.Windows.Forms.Form
$owner.TopMost = $true
$owner.ShowInTaskbar = $false
$owner.FormBorderStyle = 'None'
$owner.Opacity = 0
$owner.StartPosition = 'CenterScreen'
$owner.Show()
$owner.Activate()
try {
  if ($req.kind -eq 'folder') {
    $path = [ReleaseWebFolderPicker]::Pick($owner.Handle, $req.title, $req.initial)
  } else {
    $dialog = New-Object System.Windows.Forms.OpenFileDialog
    $dialog.Title = $req.title
    $dialog.Filter = $req.filter
    $dialog.CheckFileExists = $true
    if ($req.initial -and (Test-Path -LiteralPath $req.initial)) {
      $item = Get-Item -LiteralPath $req.initial
      if ($item.PSIsContainer) { $dialog.InitialDirectory = $item.FullName } else { $dialog.InitialDirectory = $item.DirectoryName; $dialog.FileName = $item.Name }
    }
    $path = if ($dialog.ShowDialog($owner) -eq 'OK') { $dialog.FileName } else { $null }
  }
} finally {
  $owner.Close()
}
if ($path) { [Console]::Out.Write($path) }
`;

function run(command, args, input) {
  return new Promise((resolve, reject) => {
    const child = spawn(command, args, { windowsHide: false });
    let stdout = '';
    let stderr = '';
    child.stdout.setEncoding('utf8');
    child.stdout.on('data', (d) => (stdout += d));
    child.stderr.on('data', (d) => (stderr += d));
    child.on('error', reject);
    child.on('close', (code) => resolve({ code, stdout, stderr }));
    child.stdin.end(input ?? '');
  });
}

/** PowerShell 在输出被重定向时把错误写成 CLIXML；取出其中的错误文字。 */
export function readPowerShellError(stderr) {
  if (!stderr.includes('#< CLIXML')) return stderr.trim();
  const messages = [...stderr.matchAll(/<S S="Error">([\s\S]*?)<\/S>/g)].map((m) =>
    m[1]
      .replace(/_x([0-9A-Fa-f]{4})_/g, (_, hex) => String.fromCharCode(parseInt(hex, 16)))
      .replace(/&lt;/g, '<')
      .replace(/&gt;/g, '>')
      .replace(/&quot;/g, '"')
      .replace(/&apos;/g, "'")
      .replace(/&amp;/g, '&'),
  );
  return messages.join('').trim();
}

function appleString(text) {
  return '"' + String(text ?? '').replace(/\\/g, '\\\\').replace(/"/g, '\\"') + '"';
}

let busy = false;

/**
 * 弹出选择窗口。kind：'folder' 或 'key'（'check' 只在 Windows 上编译选择框代码、不弹窗，自测用）。
 * 返回 { path }（取消时 path 为 null）或 { unsupported: true }。
 * 同一时间只弹一个。
 */
export async function pick(kind, { title, initial } = {}) {
  if (busy) throw Object.assign(new Error('已有一个选择窗口打开着。'), { status: 409 });
  busy = true;
  try {
    if (process.platform === 'win32') {
      const request = Buffer.from(
        JSON.stringify({ kind, title, initial: initial ?? '', filter: '私钥 (*.key)|*.key|所有文件 (*.*)|*.*' }),
        'utf8',
      ).toString('base64');
      const { code, stdout, stderr } = await run(
        'powershell.exe',
        ['-NoProfile', '-NonInteractive', '-STA', '-ExecutionPolicy', 'Bypass', '-EncodedCommand', Buffer.from(WINDOWS_SCRIPT, 'utf16le').toString('base64')],
        request,
      );
      if (code !== 0) {
        const message = readPowerShellError(stderr);
        console.error(`选择窗口打开失败：\n${message}`);
        throw new Error(`选择窗口打开失败：${message.split(/\r?\n/)[0] || code}`);
      }
      return { path: stdout.trim() || null };
    }

    if (process.platform === 'darwin') {
      const choose = kind === 'folder' ? 'choose folder' : 'choose file';
      const location = initial ? ` default location (POSIX file ${appleString(initial)})` : '';
      const script = `try\nPOSIX path of (${choose} with prompt ${appleString(title)}${location})\non error number -128\nreturn ""\nend try`;
      const { code, stdout, stderr } = await run('/usr/bin/osascript', ['-e', script]);
      if (code !== 0) throw new Error(`选择窗口打开失败：${stderr.trim() || code}`);
      const path = stdout.trim().replace(/\/$/, '');
      return { path: path || null };
    }

    const zenityArgs = ['--file-selection', `--title=${title ?? ''}`];
    if (kind === 'folder') zenityArgs.push('--directory');
    if (initial) zenityArgs.push(`--filename=${initial}`);
    const result = await run('zenity', zenityArgs).catch(() => null);
    if (!result) return { unsupported: true };
    return { path: result.code === 0 ? result.stdout.trim() || null : null };
  } finally {
    busy = false;
  }
}
