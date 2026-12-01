import { defineConfig } from "vitest/config";

export default defineConfig({
  test: {
    globals: true,
    environment: "node", // тест React переключает среду на jsdom docblock-комментарием в самом файле
  },
});
