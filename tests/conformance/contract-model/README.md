# Contract model test vectors

Each folder is one vector:

- `Contract.cs`: a contract and the records, unions and enums it uses, which compile against `AdamE.Oahu` with nullable reference types enabled.
- `signature.txt`: the contract's canonical signature.
- `hash.txt`: the contract hash, as 16 lower-case hexadecimal digits.

Each file ends with a line feed that is not part of the value. [The contract model](../../../docs/contract-model.md) says what the signature holds and how the hash is computed.

Everything that computes the model, the signature or the hash passes these vectors. The analyzer's tests read each contract from source and from a compiled assembly, check its signature and hash, and hash each signature on its own.
