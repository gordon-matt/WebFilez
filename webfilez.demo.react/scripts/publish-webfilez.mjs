// Publishes WebFilez.CustomElements, whose output vite.config.js serves at /_framework and /_content.
// Skips the publish when output already exists, unless run with --force (npm run webfilez).
import { execFileSync } from 'node:child_process';
import { existsSync } from 'node:fs';
import path from 'node:path';
import { webFilezOutput, webFilezProject, webFilezPublishDir } from './paths.mjs';

// The React page imports these. An older publish can exist without them.
const required = [
    '_content/WebFilez.Components/webfilez.css',
    '_content/WebFilez.Plugins.FileRobot/filerobot.js',
    '_content/WebFilez.Plugins.SuperDoc/superdoc.js',
    '_content/WebFilez.Plugins.FortuneSheet/fortunesheet.js',
    '_framework/blazor.webassembly.js',
];

const force = process.argv.includes('--force');
const missing = required.filter(file => !existsSync(path.join(webFilezOutput, file)));

if (!force && existsSync(webFilezOutput) && missing.length === 0) {
    console.log('WebFilez custom element already published. Run "npm run webfilez" to republish.');
    process.exit(0);
}

console.log('Publishing the WebFilez custom element...');
execFileSync('dotnet', ['publish', webFilezProject, '-c', 'Release', '-o', webFilezPublishDir, '--nologo', '--ignore-failed-sources'], { stdio: 'inherit' });
