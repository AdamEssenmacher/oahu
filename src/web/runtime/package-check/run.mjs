// Loads the built package by its own name, as Node resolves it for an application, and round-trips one value.
import { OahuReader, OahuWriter } from "@oahu/runtime";

const bytes = OahuWriter.encode((writer) => {
  writer.writeString("built");
  writer.writeLong(-(2n ** 63n));
});
const [text, long] = OahuReader.decode(bytes, (reader) => [reader.readString(), reader.readLong()]);
if (text !== "built" || long !== -(2n ** 63n)) {
  console.error("The built package did not round-trip a value.");
  process.exit(1);
}
console.log("The built package loads and round-trips a value.");
