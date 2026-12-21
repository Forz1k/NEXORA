# QA source identity before physical-kit assembly

`setup/verify-qa-git-provenance.py` is a read-only preflight. Use the independent digest of an authenticated successful Actions artifact and the exact Git checkout for the three supplied objects. This verifies build-source identity, not artifact publisher signature, QA pass status, binary behavior or physical acceptance. Require successful actions separately; keep using the packer's binary manifests and independently verify the finished package before Windows staging.

```console
python setup/verify-qa-git-provenance.py --repo . --artifact <hosted.zip> --artifact-sha256 <actions-sha256> --base <tested-base-commit> --source <pr-head> --tested <tested-pr-merge>
```

The GitHub comparison baseline can be stale. Determine the real ordered parents of the tested merge and verify its first parent matches the intended current stacked feature head; pass that exact SHA as `--base`. CLI checks equal locally resolved source/tested tree IDs and compares both embedded hosted receipts. `--require-stacked` additionally blocks a feature head which does not include that base in its ancestry. The default allows recording equal build trees with a reported ancestry divergence, which is not approval to merge.

For the accepted V17 evidence, PR #39 base is PR #38 head `b9c3e51decae0a23bdc5697ff05386503c634457`. PR #40 metadata showed base `586e11aa6070b9c07889d8579884715f72cbf9a6`, two commits behind #39 head `305ed9dce308e4ec83147e068cc0e37e60605ce6`. PR #40 head `5b49b6487af93dd70efe740810836b290036c031` does not descend from current #39. The actual tested merge `687844d0d2c7e49e7f370c25cc4ebc54aa4e583f` has parents `305ed9d...` and `5b49b64...` in that order, and its tree exactly matches #40 head `a82f1319d9274117ee5f90760462e4c9b649a79b`. Do not replace the real first parent with the old API snapshot or treat its ancestry as corrected retroactively. No V17 candidate or package must be regenerated to add this verification.
