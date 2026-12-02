import { readFileSync, existsSync } from "node:fs";
import { resolve } from "node:path";

function restoredAssets() {
    const assets = JSON.parse(readFileSync(new URL("../AppBlocks.Tests/obj/project.assets.json", import.meta.url), "utf8"));
    const library = Object.values(assets.libraries).find(entry => entry.path?.startsWith("umbraco.cms.staticassets/"));
    const path = library && Object.keys(assets.packageFolders).map(root => resolve(root, library.path, "staticwebassets")).find(existsSync);
    if (!path) throw new Error("Restore AppBlocks.Tests before running the browser tests.");
    return path;
}
export const umbracoAssets = process.env.UMBRACO_ASSETS || restoredAssets();
