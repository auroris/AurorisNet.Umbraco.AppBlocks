import { nestedBlockPreviews } from "../ApplicationBlocks/block-preview.js";
import { renderReport } from "./block-preview.js";
export { default } from "./block-preview.js";
export function onInit() {
    // appReport's schema key. The host also offers it in the Forms container's grid.
    nestedBlockPreviews.set("appReport", renderReport);
}
