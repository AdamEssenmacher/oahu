import { chromium, type Browser, type Page } from "playwright-core";

/**
 * Headless Google Chrome, as installed, or the Chromium that OAHU_CHROME names. Nothing is downloaded: playwright-core
 * carries no browser.
 */
export async function launch(): Promise<Browser> {
  const executable = process.env["OAHU_CHROME"];
  return chromium.launch(
    executable === undefined || executable === "" ? { channel: "chrome" } : { executablePath: executable },
  );
}

/** A loaded page, with everything it wrote to the console and every error it let go. */
export class Loaded {
  readonly console: { readonly type: string; readonly text: string }[] = [];
  readonly pageErrors: string[] = [];

  private constructor(readonly page: Page) {
    page.on("console", (message) => this.console.push({ type: message.type(), text: message.text() }));
    page.on("pageerror", (error) => this.pageErrors.push(error.message));
    page.on("crash", () => this.pageErrors.push("The browser's page crashed."));
  }

  /** Loads the address in a page of its own, with the time limit of everything the test then asks of it. */
  static async load(browser: Browser, address: string, limit: number): Promise<Loaded> {
    const page = await browser.newPage();
    page.setDefaultTimeout(limit);
    // Before the page navigates, so nothing is missed.
    const loaded = new Loaded(page);
    await page.goto(address);
    return loaded;
  }

  /** The console's errors, where a browser shows what C# writes to standard error. */
  get consoleErrors(): string[] {
    return this.texts("error");
  }

  /** The console's plain logs, where a browser shows what C# writes to standard output. */
  get consoleLogs(): string[] {
    return this.texts("log");
  }

  get consoleTexts(): string[] {
    return this.console.map((message) => message.text);
  }

  describe(): string {
    return [
      ...this.console.map((message) => `console ${message.type}: ${message.text}`),
      ...this.pageErrors.map((error) => `page error: ${error}`),
    ].join("\n");
  }

  async close(): Promise<void> {
    await this.page.close();
  }

  private texts(type: string): string[] {
    return this.console.filter((message) => message.type === type).map((message) => message.text);
  }
}
