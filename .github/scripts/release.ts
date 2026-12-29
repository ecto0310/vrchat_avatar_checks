import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { appendFileSync, readFileSync, writeFileSync } from 'node:fs';

const PACKAGE_ID = 'jp.ecto0310.avatar-checks';
const MANIFEST_PATH = 'package.json';
const RELEASE_FIELDS = 'tagName,isDraft,isPrerelease,assets';
const RELEASE_REF = 'refs/heads/main';
const RELEASE_KINDS = {
  beta: 'prerelease',
  patch: 'stable (patch)',
  minor: 'stable (minor)',
  major: 'stable (major)',
} as const;
const VERSION_PATTERN = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-beta\.(0|[1-9]\d*))?$/;

const PACKAGE_FILES = [
  'Editor', 'Editor.meta',
  MANIFEST_PATH, `${MANIFEST_PATH}.meta`,
  'README.md', 'README.md.meta',
] as const;
const BOT_CONFIG = [
  '-c', 'user.name=github-actions[bot]',
  '-c', 'user.email=41898282+github-actions[bot]@users.noreply.github.com',
] as const;
const BETA_FLAGS = ['--prerelease', '--latest=false'] as const;
const STABLE_FLAGS = ['--latest'] as const;

type PublishedRelease = {
  tagName: string;
  isDraft: boolean;
  isPrerelease: boolean;
  assets: { name: string; state: string }[];
};

type ReleaseInputs = { kind: string; output: string };
type Release = { version: string; tag: string; zip: string };

/**
 * main 上の手動実行だけを許可し、公開方法と VPM 通知用の出力先を取得する。
 *
 * @return {ReleaseInputs} 選択された公開方法と GitHub Actions の出力ファイルのパス。
 */
function readInputs(): ReleaseInputs {
  const { GITHUB_EVENT_NAME, GITHUB_REF, GITHUB_OUTPUT, RELEASE_KIND } = process.env;
  assert.equal(GITHUB_EVENT_NAME, 'workflow_dispatch');
  assert.equal(GITHUB_REF, RELEASE_REF);
  assert(GITHUB_OUTPUT && RELEASE_KIND, 'Missing release inputs');
  return { kind: RELEASE_KIND, output: GITHUB_OUTPUT };
}

/**
 * 現在の版と Actions で選択した公開方法から、次のバージョンを決める。
 * ベータ中は連番だけを進め、stable (patch) では同じパッチ番号で正式版にする。
 *
 * @param {string} current - package.json に記載された現在のバージョン。
 * @param {string} kind - prerelease、stable (patch)、stable (minor)、stable (major) のいずれか。
 * @return {string} 次に公開する v なしのバージョン。
 */
function nextVersion(current: string, kind: string): string {
  const match = VERSION_PATTERN.exec(current);
  assert(match, 'Expected X.Y.Z or X.Y.Z-beta.N');
  const [, major, minor, patch, beta] = match;
  const nextPatch = BigInt(patch) + (beta === undefined ? 1n : 0n);
  const base = `${major}.${minor}.${nextPatch}`;

  switch (kind) {
    case RELEASE_KINDS.beta:
      return `${base}-beta.${BigInt(beta ?? 0) + 1n}`;
    case RELEASE_KINDS.patch:
      return base;
    case RELEASE_KINDS.minor:
      return `${major}.${BigInt(minor) + 1n}.0`;
    case RELEASE_KINDS.major:
      return `${BigInt(major) + 1n}.0.0`;
    default:
      throw new Error('Invalid release kind');
  }
}

/**
 * 実行ログを Actions に表示し、コマンドが失敗した時点で後続の処理を止める。
 *
 * @param {string} command - 実行するコマンド名。
 * @param {...string} args - コマンドに渡す引数。各要素を独立した引数として扱う。
 * @return {void} 標準出力と標準エラーは実行元に引き継ぐ。
 */
function run(command: string, ...args: string[]): void {
  execFileSync(command, args, { stdio: 'inherit' });
}

/**
 * パッケージ ID を照合し、書き込み前にバージョン、タグ、配布ファイル名を確定する。
 *
 * @param {string} kind - Actions で選択した公開方法。
 * @return {Release} package.json に書き込んだバージョンと、対応するタグ名、ZIP 名。
 */
function prepareRelease(kind: string): Release {
  const pkg = JSON.parse(readFileSync(MANIFEST_PATH, 'utf8'));
  assert.equal(pkg.name, PACKAGE_ID);
  const subject = git('log', '-1', '--format=%s');
  if (subject === releaseMessage(pkg.version)) {
    const previous = findRelease(`v${pkg.version}`);
    assert(previous && !previous.isDraft, 'Previous release incomplete. Re-run its failed job.');
  }
  const version = nextVersion(pkg.version, kind);
  const tag = `v${version}`;
  const zip = `${PACKAGE_ID}-${tag}.zip`;

  pkg.version = version;
  writeFileSync(MANIFEST_PATH, JSON.stringify(pkg, null, 2) + '\n');
  return { version, tag, zip };
}

/**
 * @param {...string} args - 読み取り用の Git コマンドと引数。
 * @return {string} 前後の空白を除いた標準出力。
 */
function git(...args: string[]): string {
  return execFileSync('git', args, { encoding: 'utf8' }).trim();
}

/**
 * @param {string} version - 公開する版。
 * @return {string} 未完了のリリースを判別するためのコミット件名。
 */
function releaseMessage(version: string): string {
  return `[chore] Avatar Checks ${version} のリリース準備`;
}

/**
 * 下書きも検索する。通信・認証エラーを未作成と誤認しない。
 * @param {string} tag - 検索対象のタグ。
 * @return {PublishedRelease | undefined} 未作成の場合だけ undefined。
 */
function findRelease(tag: string): PublishedRelease | undefined {
  const result = spawnSync('gh', ['release', 'view', tag, '--json', RELEASE_FIELDS], { encoding: 'utf8' });
  if (result.error) throw result.error;
  if (result.status !== 0) {
    if (result.stderr.trim() === 'release not found') return undefined;
    throw new Error(result.stderr || 'Release lookup failed');
  }
  const release: PublishedRelease = JSON.parse(result.stdout);
  assert.equal(release.tagName, tag);
  return release;
}

/**
 * 再実行時は元のコミットと更新後のツリーを照合し、別の変更に付いたタグを拒否する。
 * @param {Release} release - 今回の公開対象。
 * @return {string | undefined} 既に push された公開コミット。新規なら undefined。
 */
function existingCommit({ tag, version }: Release): string | undefined {
  const ref = `refs/tags/${tag}`;
  if (!git('ls-remote', '--refs', 'origin', ref)) return undefined;
  run('git', 'fetch', '--no-tags', 'origin', ref);
  const commit = git('rev-parse', 'FETCH_HEAD^{commit}');
  // 深さ 1 の checkout でも親を確認できるよう、コミット本体のヘッダーを読む。
  const header = git('cat-file', '-p', commit).split('\n\n', 1)[0];
  const parents = header.split('\n').filter(line => line.startsWith('parent '));
  assert.deepEqual(parents, [`parent ${git('rev-parse', 'HEAD')}`], 'Tag has a different parent');
  assert.equal(git('log', '-1', '--format=%s', commit), releaseMessage(version));
  run('git', 'diff', '--exit-code', '--quiet', commit, '--');
  return commit;
}

/**
 * 新規の場合だけコミットとタグを作成し、ZIP の検証後に一括で push する。
 * @param {Release} release - 生成するタグと ZIP の情報。
 * @return {void} 再実行時は既存タグのコミットから同じ ZIP を復元する。
 */
function prepareArchive(release: Release): void {
  const { version, tag, zip } = release;
  const commit = existingCommit(release);
  if (!commit) {
    run('git', ...BOT_CONFIG, 'commit', '-m', releaseMessage(version), '--', MANIFEST_PATH);
    run('git', 'tag', tag);
  }
  run('git', 'archive', '--format=zip', '-o', zip, commit ?? 'HEAD', '--', ...PACKAGE_FILES);
  run('unzip', '-t', zip);
  if (!commit) {
    run('git', 'push', '--atomic', 'origin', `HEAD:${RELEASE_REF}`, `refs/tags/${tag}`);
  }
}

/**
 * ZIP 転送中に失敗した下書きは再利用し、公開済みのアセットは変更しない。
 * @param {Release} release - タグと検証済み ZIP。
 * @param {string} kind - Actions で選択した公開方法。
 * @return {void} 公開が完了している場合だけ正常終了する。
 */
function publishRelease({ tag, zip }: Release, kind: string): void {
  const beta = kind === RELEASE_KINDS.beta;
  const flags = beta ? BETA_FLAGS : STABLE_FLAGS;
  const existing = findRelease(tag);
  if (!existing) {
    run('gh', 'release', 'create', tag, zip, '--verify-tag', ...flags, '--title', tag, '--generate-notes');
    return;
  }
  assert.equal(existing.isPrerelease, beta, 'Release type mismatch');
  if (existing.isDraft) {
    run('gh', 'release', 'upload', tag, zip, '--clobber');
    run('gh', 'release', 'edit', tag, '--draft=false', ...flags);
    return;
  }
  assert(existing.assets.some(asset => asset.name === zip && asset.state === 'uploaded'),
    'Published release is missing the expected ZIP');
}

/**
 * GitHub への公開が完了した場合だけ、後続の VPM 更新ジョブにバージョンを渡す。
 *
 * @return {void} 公開したバージョンを GITHUB_OUTPUT に書き込む。
 */
function main(): void {
  const { kind, output } = readInputs();
  const release = prepareRelease(kind);
  prepareArchive(release);
  publishRelease(release, kind);
  appendFileSync(output, `version=${release.version}\n`);
}

main();
