// A small database for the builder's browser tests, as the management API describes it.
const tables = {
    CUSTOMERS: ["CUSTOMER_ID INTEGER", "NAME TEXT", "REGION TEXT", "ACCOUNT_REP INTEGER"],
    ORDERS: ["ORDER_ID INTEGER", "CUSTOMER_ID INTEGER", "STATUS TEXT", "ORDER_DATE TEXT", "TAKEN_BY INTEGER"],
    ORDER_LINES: ["LINE_ID INTEGER", "ORDER_ID INTEGER", "PRODUCT_ID INTEGER", "QUANTITY INTEGER", "UNIT_PRICE REAL"],
    PRODUCTS: ["PRODUCT_ID INTEGER", "TITLE TEXT", "CATEGORY_KEY INTEGER"],
    PRODUCT_CATEGORY: ["KEY INTEGER", "LABEL TEXT"],
    STAFF: ["STAFF_ID INTEGER", "FULL_NAME TEXT", "MANAGER_ID INTEGER"],
};
const links = [["CUSTOMERS", "ACCOUNT_REP", "STAFF", "STAFF_ID"], ["ORDERS", "CUSTOMER_ID", "CUSTOMERS", "CUSTOMER_ID"], ["ORDERS", "TAKEN_BY", "STAFF", "STAFF_ID"],
    ["ORDER_LINES", "ORDER_ID", "ORDERS", "ORDER_ID"], ["ORDER_LINES", "PRODUCT_ID", "PRODUCTS", "PRODUCT_ID"], ["STAFF", "MANAGER_ID", "STAFF", "STAFF_ID"]];

export const catalog = {
    dialect: "sqlite",
    tables: Object.entries(tables).map(([name, [first]]) => ({ schema: null, name, bare: true, key: [first.split(" ")[0]] })),
    links: links.map(([table, column, toTable, toColumn]) => ({ schema: null, table, columns: [column], toSchema: null, toTable, toColumns: [toColumn] })),
};
/** The columns of a table by its name as the SQL has it. */
export const columns = written => {
    const name = written.replaceAll('"', "").toUpperCase();
    return tables[name] ? { schema: null, name, columns: tables[name].map(column => { const [called, type] = column.split(" "); return { name: called, type }; }) } : null;
};
