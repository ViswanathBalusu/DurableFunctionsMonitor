// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

import * as path from 'path';

import { type DotnetRuntime, type FrameworkRequirement, areRequirementsMet, getFrameworkTitle, getMainRequirement, isRequirementMet } from './dotnetRuntime';
import { formatVersion } from './versions';

// What deciding about the .NET runtime needs from the outside
export type DotnetResolverDeps = {

    // The runtimes a dotnet has. Without a path: the one that is on PATH. Undefined, when there is no such dotnet.
    listRuntimes: (dotnetPath?: string) => Promise<DotnetRuntime[] | undefined>;

    // Gets a dotnet that has the runtimes, installing them if needed (the .NET Install Tool does that). Returns the path to it,
    // or undefined, when that is not possible (the tool is not there, the user said no, the download failed).
    acquire?: (requirements: FrameworkRequirement[]) => Promise<string | undefined>;

    // The environment the backend is going to be started in
    env: NodeJS.ProcessEnv;

    log?: (line: string) => void;
};

export type DotnetResolution =
    // The runtime is there. 'env' has to be added to the environment of the backend (it is empty when the runtime was found on PATH).
    { status: 'ok', env: NodeJS.ProcessEnv }
    // It is not, and cannot be had
    | { status: 'missing', message: string };

// Makes sure that the machine has the .NET runtimes a backend was built for (all of them: the .NET runtime, and the
// ASP.NET Core runtime for a backend on ASP.NET Core)
export async function resolveDotnetRuntime(requirements: FrameworkRequirement[] | undefined, deps: DotnetResolverDeps): Promise<DotnetResolution> {

    // Nothing is asked: a self-contained backend carries its runtime
    const main = getMainRequirement(requirements ?? []);
    if (!requirements || !main) {
        return { status: 'ok', env: {} };
    }

    const describe = (r: FrameworkRequirement) => `${r.name} ${r.version.major}.${r.version.minor}.${r.version.patch}`;

    // The dotnet the user has
    const onPath = await deps.listRuntimes();
    if (!!onPath && areRequirementsMet(onPath, requirements)) {
        return { status: 'ok', env: {} };
    }

    // The dotnet DOTNET_ROOT points to, which the host starts the worker with when it is set
    const root = deps.env['DOTNET_ROOT'];
    if (root) {

        const dotnetPath = path.join(root, process.platform === 'win32' ? 'dotnet.exe' : 'dotnet');
        const inRoot = await deps.listRuntimes(dotnetPath);

        if (!!inRoot && areRequirementsMet(inRoot, requirements)) {
            return { status: 'ok', env: {} };
        }
    }

    if (!onPath) {
        deps.log?.(`.NET runtime ${requirements.map(describe).join(' and ')} was not found (there is no dotnet on PATH).`);
    } else {
        for (const requirement of requirements.filter(r => !isRequirementMet(onPath, r))) {
            const installed = onPath.filter(r => r.name === requirement.name).map(r => formatVersion(r.version)).join(', ');
            deps.log?.(`.NET runtime ${describe(requirement)} was not found (installed: ${installed || 'none of it'}).`);
        }
    }

    // One more way: let somebody install it
    const acquired = await deps.acquire?.(requirements);

    if (acquired) {

        const runtimes = await deps.listRuntimes(acquired);

        if (!!runtimes && areRequirementsMet(runtimes, requirements)) {

            const folder = path.dirname(acquired);
            const pathVariable = deps.env['PATH'] !== undefined ? 'PATH' : (deps.env['Path'] !== undefined ? 'Path' : 'PATH');

            return {
                status: 'ok',
                env: {
                    DOTNET_ROOT: folder,
                    // First on PATH, so that this is the dotnet that is found
                    [pathVariable]: `${folder}${path.delimiter}${deps.env[pathVariable] ?? ''}`
                }
            };
        }

        deps.log?.(`The dotnet that was provided (${acquired}) does not have ${requirements.map(describe).join(' and ')} either.`);
    }

    const title = getFrameworkTitle(main.name);

    return {
        status: 'missing',
        message: `The backend needs the ${title} runtime ${main.version.major}.${main.version.minor}.${main.version.patch} (${main.name}), and it is not installed. ` +
            `Install the ${title} ${main.version.major} runtime from https://dotnet.microsoft.com/download/dotnet/${main.version.major}.0 and start the monitor again.`
    };
}
