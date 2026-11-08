import { it } from "vitest";
import { scan } from "./no-literal-text.test";
import { join } from "node:path";
it("list", () => {
  for (const f of (process.env.FILES ?? "").split(",")) for (const x of scan(join(__dirname, "..", f))) console.log("LIT", `${x.file}:${x.line}`, JSON.stringify(x.text));
});
