// 最小的 zip 写入：只用 Node 自带的 zlib（deflate 与 crc32），不依赖 npm 包。
// 只写普通文件条目，文件名按 UTF-8（通用标志位 11）；不支持 ZIP64，超过 4 GiB 或 65535 个条目直接报错。
// 启动器用 .NET 的 ZipArchive 解包，标准 zip 即可。

import { readFile, stat } from 'node:fs/promises';
import zlib from 'node:zlib';

const MAX_32 = 0xffffffff;

/** 本地时间转 DOS 日期与时间（2 秒精度，1980 年以前按 1980-01-01）。 */
export function dosDateTime(date) {
  if (date.getFullYear() < 1980) return { time: 0, date: (0 << 9) | (1 << 5) | 1 };
  return {
    time: (date.getHours() << 11) | (date.getMinutes() << 5) | Math.floor(date.getSeconds() / 2),
    date: ((date.getFullYear() - 1980) << 9) | ((date.getMonth() + 1) << 5) | date.getDate(),
  };
}

/**
 * 把文件打成 zip 字节。files：[{ path（/ 分隔的相对路径）, fullPath }]，按给定顺序写入。
 * onFile(file, size) 在每个文件读完后调用，用于进度。返回 Buffer。
 */
export async function createZip(files, { level = 9, onFile } = {}) {
  if (files.length > 0xffff) throw new Error('条目超过 65535 个，不支持。');
  const chunks = [];
  const central = [];
  let offset = 0;
  for (const file of files) {
    const data = await readFile(file.fullPath);
    const { mtime } = await stat(file.fullPath);
    const name = Buffer.from(file.path, 'utf8');
    const crc = zlib.crc32(data);
    const deflated = zlib.deflateRawSync(data, { level });
    const stored = deflated.length >= data.length;
    const body = stored ? data : deflated;
    const method = stored ? 0 : 8;
    const { time, date } = dosDateTime(mtime);
    if (data.length > MAX_32 || offset + 30 + name.length + body.length > MAX_32) throw new Error('安装包超过 4 GiB，不支持。');

    const local = Buffer.alloc(30);
    local.writeUInt32LE(0x04034b50, 0);
    local.writeUInt16LE(20, 4); // 解压所需版本 2.0
    local.writeUInt16LE(0x0800, 6); // UTF-8 文件名
    local.writeUInt16LE(method, 8);
    local.writeUInt16LE(time, 10);
    local.writeUInt16LE(date, 12);
    local.writeUInt32LE(crc, 14);
    local.writeUInt32LE(body.length, 18);
    local.writeUInt32LE(data.length, 22);
    local.writeUInt16LE(name.length, 26);
    local.writeUInt16LE(0, 28);

    const header = Buffer.alloc(46);
    header.writeUInt32LE(0x02014b50, 0);
    header.writeUInt16LE(20, 4); // 生成版本：MS-DOS / 2.0
    header.writeUInt16LE(20, 6);
    header.writeUInt16LE(0x0800, 8);
    header.writeUInt16LE(method, 10);
    header.writeUInt16LE(time, 12);
    header.writeUInt16LE(date, 14);
    header.writeUInt32LE(crc, 16);
    header.writeUInt32LE(body.length, 20);
    header.writeUInt32LE(data.length, 24);
    header.writeUInt16LE(name.length, 28);
    // 30 额外字段长度、32 注释长度、34 起始磁盘、36 内部属性、38 外部属性：均为 0
    header.writeUInt32LE(offset, 42);
    central.push(header, name);

    chunks.push(local, name, body);
    offset += local.length + name.length + body.length;
    onFile?.(file, data.length);
  }
  const centralSize = central.reduce((sum, b) => sum + b.length, 0);
  if (offset + centralSize > MAX_32) throw new Error('安装包超过 4 GiB，不支持。');
  const end = Buffer.alloc(22);
  end.writeUInt32LE(0x06054b50, 0);
  end.writeUInt16LE(files.length, 8);
  end.writeUInt16LE(files.length, 10);
  end.writeUInt32LE(centralSize, 12);
  end.writeUInt32LE(offset, 16);
  return Buffer.concat([...chunks, ...central, end]);
}

/** 读取 zip 中央目录，返回 [{ name, size, compressedSize, method, crc }]；用于自检与测试。 */
export function listZip(buffer) {
  let eocd = -1;
  for (let i = buffer.length - 22; i >= Math.max(0, buffer.length - 22 - 0xffff); i--) {
    if (buffer.readUInt32LE(i) === 0x06054b50) {
      eocd = i;
      break;
    }
  }
  if (eocd < 0) throw new Error('不是合法的 zip：找不到中央目录结尾。');
  const count = buffer.readUInt16LE(eocd + 10);
  let p = buffer.readUInt32LE(eocd + 16);
  const entries = [];
  for (let i = 0; i < count; i++) {
    if (buffer.readUInt32LE(p) !== 0x02014b50) throw new Error('不是合法的 zip：中央目录损坏。');
    const nameLength = buffer.readUInt16LE(p + 28);
    const extraLength = buffer.readUInt16LE(p + 30);
    const commentLength = buffer.readUInt16LE(p + 32);
    entries.push({
      method: buffer.readUInt16LE(p + 10),
      crc: buffer.readUInt32LE(p + 16),
      compressedSize: buffer.readUInt32LE(p + 20),
      size: buffer.readUInt32LE(p + 24),
      offset: buffer.readUInt32LE(p + 42),
      name: buffer.subarray(p + 46, p + 46 + nameLength).toString('utf8'),
    });
    p += 46 + nameLength + extraLength + commentLength;
  }
  return entries;
}
