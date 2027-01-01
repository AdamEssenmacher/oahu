import assert from "node:assert/strict";
import { test } from "node:test";
import { OahuFormatError, OahuReader, OahuWriteError, OahuWriter } from "../../src/index.js";
import {
  array,
  conformance,
  fromHex,
  keepsNaNBits,
  object,
  readJson,
  text,
  toHex,
  type Json,
} from "../support/files.js";
import { VectorCodec } from "./vectorCodec.js";

// One test for each vector of the file every implementation of the wire format reads, in place in the checkout, as
// its README says a harness checks each kind. The codec follows the file's type declarations as a generated codec
// follows a contract's. A reader's and a writer's failure carry the file's own code, so the cause is compared as it is.
const file = object(readJson(conformance("wire-format", "vectors.json")), "vectors.json");
const codec = new VectorCodec(file["types"]);
const vectors = array(file["vectors"], "vectors").map((entry) => object(entry, "a vector"));

// A NaN's bits, in the JSON a double is written as: all ones in the exponent and a fraction that is not zero.
const nanBits = /"[7f]ff(?!0{13})[0-9a-f]{13}"/;

test("the file has vectors", () => {
  assert.ok(vectors.length > 0);
});

for (const vector of vectors) {
  const name = text(vector["name"], "a vector's name");
  const type = text(vector["type"], `the type of ${name}`);
  const kind = text(vector["kind"], `the kind of ${name}`);
  const value = (field: string): Json => {
    const found = vector[field];
    if (found === undefined) throw new Error(`${name} has no ${field}.`);
    return found;
  };
  const decode = (): Json =>
    OahuReader.decode(fromHex(text(vector["hex"], `the hex of ${name}`)), (reader) => codec.read(reader, type));
  const encode = (): string =>
    toHex(
      OahuWriter.encode((writer) => {
        codec.write(writer, type, value("value"));
      }),
    );

  test(name, (context) => {
    switch (kind) {
      case "round-trip":
      case "decode-only":
      case "encode-only": {
        const expected = value(kind === "encode-only" ? "reads" : "value");
        // An engine that does not keep a NaN's bits cannot be held to them, and this says so instead of passing.
        if (!keepsNaNBits && type.includes("double") && nanBits.test(JSON.stringify(expected))) {
          context.skip("This JavaScript engine does not keep a NaN's sign and payload.");
          return;
        }
        assert.deepStrictEqual(decode(), expected);
        if (kind === "decode-only" && vector["writes"] === undefined) return;
        assert.equal(encode(), text(value(kind === "decode-only" ? "writes" : "hex"), "the bytes to write"));
        return;
      }
      case "reject":
        assert.throws(decode, (failure) => {
          assert.ok(failure instanceof OahuFormatError, `rejected with ${String(failure)}`);
          assert.equal(failure.reason, vector["reason"]);
          return true;
        });
        return;
      case "refuse":
        assert.throws(encode, (failure) => {
          assert.ok(failure instanceof OahuWriteError, `refused with ${String(failure)}`);
          assert.equal(failure.reason, vector["reason"]);
          return true;
        });
        return;
      default:
        assert.fail(`${name} is of a kind no harness knows: ${kind}.`);
    }
  });
}
