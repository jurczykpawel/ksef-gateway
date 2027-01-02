// Stops a change of the product that leaves the documentation behind: `node scripts/docs-gate.mjs <base>` compares <base>...HEAD.
import { execFileSync } from 'node:child_process';

// What a user runs, imports or configures; tests, CI and library versions are not part of it.
const PRODUCT = /^(src\/KSeFGateway\.Api\/.+\.(cs|json)|pdf-service\/src\/.+|tools\/.+\.cs|examples\/n8n\/[^/]+\.json|deploy\/.+\.(bicep|ya?ml|sh|json|tf)|render\.yaml|\.env\.example)$/;
// CHANGELOG.md says what changed, a page says how it works now, so the changelog alone is not enough.
const PAGE = /^(README(\.en)?\.md|docs\/.+\.md|(examples|deploy)\/.*README\.md)$/;
const TRANSLATIONS = [['README.md', 'README.en.md'], ['docs/migration-v2.pl.md', 'docs/migration-v2.md']];

/** What is missing, or undefined when the change may go in. */
export function docsProblem(files, message) {
  if (/^Docs: none — \S.+/m.test(message)) return;
  const reason = 'or end a commit message with a reason: "Docs: none — <reason>".';
  for (const pair of TRANSLATIONS) {
    const [changed] = pair.filter(page => files.includes(page));
    const missing = pair.find(page => !files.includes(page));
    if (changed && missing) return `${changed} changed without its translation ${missing}.\nUpdate both, ${reason}`;
  }
  const product = files.filter(file => PRODUCT.test(file));
  if (!product.length || files.some(file => PAGE.test(file))) return;
  return `The product changed, but no documentation page did:\n${product.map(file => `  ${file}`).join('\n')}\nUpdate the page that describes it, ${reason}`;
}

if (import.meta.main ?? process.argv[1] === import.meta.filename) {
  const git = (...args) => execFileSync('git', args, { encoding: 'utf8' });
  const base = process.argv[2];
  const problem = docsProblem(git('diff', '--name-only', `${base}...HEAD`).trim().split('\n'), git('log', '--format=%B', `${base}..HEAD`));
  if (problem) {
    console.error(problem);
    process.exitCode = 1;
  }
}
