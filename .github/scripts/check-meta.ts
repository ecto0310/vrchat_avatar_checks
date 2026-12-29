import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { dirname } from 'node:path/posix';

const META = '.meta';
const GUID = /^guid: ([0-9a-f]{32})\r?$/gim;
const FOLDER = /^folderAsset: yes\r?$/m;

/**
 * Git が追跡するファイルとその親フォルダーを列挙する。隠しディレクトリは Unity の対象外。
 *
 * @return {Set<string>} パッケージルートからの相対パスの集合。
 */
function packagePaths(): Set<string> {
  const files = execFileSync('git', ['ls-files', '-z'], { encoding: 'utf8' });
  const paths = new Set<string>();
  for (const file of files.split('\0')) {
    if (!file || file.split('/').some(part => part.startsWith('.'))) continue;
    for (let path = file; path !== '.'; path = dirname(path)) paths.add(path);
  }
  return paths;
}

/**
 * アセットと .meta の対応および GUID の一意性を検査する。
 *
 * @param {Set<string>} paths - Git が追跡するファイルとフォルダー。
 * @return {string[]} 修正が必要なパスと理由の一覧。
 */
function checkMeta(paths: Set<string>): string[] {
  const errors: string[] = [];
  const owners = new Map<string, string>();
  const folders = new Set(Array.from(paths, path => dirname(path)));
  for (const path of paths) {
    if (!path.endsWith(META)) {
      if (!paths.has(path + META)) errors.push('Missing: ' + path + META);
      continue;
    }
    const asset = path.slice(0, -META.length);
    const text = readFileSync(path, 'utf8');
    if (!paths.has(asset)) errors.push('Orphan: ' + path);
    else if (folders.has(asset) !== FOLDER.test(text)) errors.push('Invalid folderAsset: ' + path);

    const matches = Array.from(text.matchAll(GUID));
    if (matches.length !== 1) {
      errors.push('Invalid GUID: ' + path);
      continue;
    }
    const guid = matches[0][1].toLowerCase();
    const owner = owners.get(guid);
    if (owner) errors.push('Duplicate GUID ' + guid + ': ' + owner + ', ' + path);
    else owners.set(guid, path);
  }
  return errors;
}

const errors = checkMeta(packagePaths());
if (errors.length) {
  console.error(errors.join('\n'));
  process.exitCode = 1;
}
