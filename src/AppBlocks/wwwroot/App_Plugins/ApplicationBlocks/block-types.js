// The backoffice entry point populates this map from installed package definitions and live element types.
export const nestedBlockAliases = new Map();

export function blockAlias(contentTypeKey) {
    return typeof contentTypeKey === "string" ? nestedBlockAliases.get(contentTypeKey.toLowerCase()) : undefined;
}
