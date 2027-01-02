import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { test } from 'node:test';
import { docsProblem } from './docs-gate.mjs';

const root = resolve(import.meta.dirname, '..');

test('a product change needs a documentation page or a reason', () => {
  const code = 'src/KSeFGateway.Api/Invoice/InvoiceRequest.cs';
  assert.match(docsProblem([code], 'feat: a field'), /InvoiceRequest\.cs/);
  assert.match(docsProblem(['examples/n8n/sellf-ksef.json', 'CHANGELOG.md'], ''), /sellf-ksef\.json/, 'the changelog is not a page');
  assert.match(docsProblem(['pdf-service/src/app.ts'], 'Docs: none'), /reason/);
  assert.equal(docsProblem([code, 'README.md', 'README.en.md'], ''), undefined);
  assert.equal(docsProblem(['examples/n8n/sellf-ksef.json', 'examples/n8n/README.md'], ''), undefined);
  assert.equal(docsProblem([code], 'refactor: split a method\n\nDocs: none — answers are the same\n'), undefined);
});

test('a page with a translation changes in both languages', () => {
  assert.match(docsProblem(['README.md'], ''), /README\.en\.md/);
  assert.match(docsProblem(['README.en.md', 'docs/deploy.md'], ''), /translation README\.md/);
  assert.match(docsProblem(['docs/migration-v2.md'], ''), /migration-v2\.pl\.md/);
  assert.equal(docsProblem(['README.md'], 'docs: fix a typo\n\nDocs: none — a typo in Polish only'), undefined);
});

test('tests, CI and library updates pass', () => {
  assert.equal(docsProblem(['src/KSeFGateway.Api.Tests/DocsTests.cs', 'src/KSeFGateway.Api/KSeFGateway.Api.csproj', 'pdf-service/package-lock.json',
    'docker-compose.yml', '.github/workflows/ci.yml', 'examples/n8n/test/commercial.test.mjs', 'vendor/ksef-openapi/open-api.json'], ''), undefined);
});

test('every relative link in the documentation exists', () => {
  const pages = execFileSync('git', ['ls-files', '*.md'], { cwd: root, encoding: 'utf8' }).trim().split('\n');
  const wrong = pages.flatMap(page => [...readFileSync(join(root, page), 'utf8').matchAll(/\]\(([^)\s#]+)[^)]*\)/g)]
    .map(([, link]) => link).filter(link => !/^[a-z]+:/.test(link) && !existsSync(join(root, dirname(page), link)))
    .map(link => `${page}: ${link}`));
  assert.deepEqual(wrong, []);
});
