import { defineConfig } from "@playwright/test";

const sizes = [
  [320, 568],
  [390, 844],
  [540, 960],
  [640, 960],
  [768, 1024],
  [1024, 768],
  [1280, 720],
  [1920, 1080],
];
export default defineConfig({
  testDir: "./journeys",
  testMatch: "*.browser.ts",
  workers: 3,
  reporter: [["list"], ["html", { open: "never" }]],
  use: {
    baseURL: "http://localhost:3000",
    actionTimeout: 7000,
    screenshot: "only-on-failure",
    trace: "retain-on-failure",
    launchOptions: { executablePath: process.env.CHROMIUM_PATH },
  },
  projects: sizes.map(([width, height]) => ({
    name: width + "x" + height,
    use: {
      viewport: { width, height },
      hasTouch: width <= 1024,
      isMobile: width <= 1024,
    },
  })),
});
