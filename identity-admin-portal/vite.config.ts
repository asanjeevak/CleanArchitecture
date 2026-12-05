import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";

export default defineConfig({
  plugins: [react()],
  server: { host: "0.0.0.0", port: 5174 },
  build: {
    rolldownOptions: {
      output: {
        codeSplitting: {
          groups: [
            { name: "react-vendor", test: /node_modules[\\/](react|react-dom|react-router|react-router-dom|scheduler)[\\/]/, priority: 30 },
            { name: "mui-vendor", test: /node_modules[\\/](?:@mui|@emotion)[\\/]/, priority: 20 },
            { name: "oidc-vendor", test: /node_modules[\\/](?:oidc-client-ts|react-oidc-context)[\\/]/, priority: 15 },
            { name: "vendor", test: /node_modules[\\/]/, priority: 0 },
          ],
        },
      },
    },
  },
  test: { environment: "jsdom", restoreMocks: true },
});