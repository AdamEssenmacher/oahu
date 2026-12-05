# Contract model test vectors

Each folder is one vector:

- `Contract.cs`: a contract and the records, unions and enums it uses, which compile against `AdamE.Oahu` with nullable reference types enabled.
- `signature.txt`: the contract's canonical signature.
- `hash.txt`: the contract hash, as 16 lower-case hexadecimal digits.

Each file ends with a line feed that is not part of the value. [The contract model](../../../docs/contract-model.md) says what the signature holds and how the hash is computed.

Everything that computes the model, the signature or the hash passes these vectors. The analyzer's tests read each contract three times, check its signature and hash each time, and hash each signature on its own. The contract interface is in source in all three, since a contract is read only in the compilation that declares it. The records, unions and enums it uses are in source the first time, in a compiled assembly the second, and in that assembly's reference assembly the third.
