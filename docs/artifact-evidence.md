# Private installer evidence

Run the verifier against an extracted private build directory while providing the expected tested source SHA and version independently of the files. It checks the known installer leaf and metadata/checksum agreement before examining Windows Authenticode. It never runs the candidate installer. CI also runs small hash-only fixtures for altered files, a wrong expected commit, duplicate keys and additional checksum entries.

The observed Authenticode status is reported separately from SHA-256. A match with unsigned private metadata is not readiness for distribution. A trustworthy signed release also needs an approved publisher, full target Windows acceptance and the owner's explicit approval. Hardware performance and physical tests are separate from this report.
