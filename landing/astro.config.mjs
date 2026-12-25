// @ts-check
import { defineConfig } from "astro/config";
import sitemap from "@astrojs/sitemap";
import tailwindcss from "@tailwindcss/vite";

export default defineConfig({
  site: "https://ksef.techskills.academy",
  output: "static",
  trailingSlash: "never",
  integrations: [sitemap()],
  devToolbar: { enabled: false },
  vite: {
    plugins: [tailwindcss()],
    // The CSP allows neither inline scripts nor data: fonts, so no asset is inlined.
    build: { assetsInlineLimit: 0 },
  },
  build: {
    inlineStylesheets: "auto",
  },
});
