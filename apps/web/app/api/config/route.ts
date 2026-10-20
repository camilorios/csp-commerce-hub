import { readConfigFromEnv } from "../../../lib/config";

// Evaluated per request so container environment variables apply without rebuilding the image.
export const dynamic = "force-dynamic";

export function GET() {
  return Response.json(readConfigFromEnv(process.env), {
    headers: { "Cache-Control": "no-store" },
  });
}
