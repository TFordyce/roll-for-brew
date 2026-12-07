/** @type {import('next').NextConfig} */
const nextConfig = {
  // Without this, a browser's /favicon.ico probe falls through to the top-level [playerId] page, which then asks the
  // API for player "favicon.ico" (a 404 in the API logs).
  rewrites: async () => [{ source: "/favicon.ico", destination: "/icon.svg" }],
};

export default nextConfig;
