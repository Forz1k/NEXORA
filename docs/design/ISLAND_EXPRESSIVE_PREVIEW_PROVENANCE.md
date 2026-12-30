# Expressive Island — preview provenance

The preview images are derived from exact hosted Windows owned-window synthetic QA captures, not design mockups or personal desktop content.

- Renderer commit: `5c3a78a775584d500950e381b312e182df0694c7`.
- Native CI run: [52723137194](https://github.com/Forz1k/NEXORA/actions/runs/52723137194), artifact `18229790395` (`island-screens`), SHA-256 `92a8b0a18cf202c786e61e01ad9d36030e1e042c571a865858593fa2f409f1c6`.
- Baseline Claude commit: `74a4aa143e59d891648ef60d6abd15341d3ee6e6`; baseline artifact `18146516092`, SHA-256 `622f99f004807290248d325430d36d2ecef2225a069f5e8f4c9db27f3dc737ff`.
- Original Studio preview RGB matches the corresponding baseline synthetic capture pixel-for-pixel, for all twelve assets. Each new image keeps the unchanged dimensions and original silhouette alpha; its RGB matches the new synthetic capture pixel-for-pixel. The alpha matte is preserved rather than placing an opaque test background on the Studio preview. No generated art, retouching or user desktop capture.
- Existing native geometry and motion policies are preserved; no new voice functionality, album-art decoder, historical GPU readings, or physical Windows 10 qualification is asserted.

| Asset | Frame | Native RGB capture SHA-256 | Preserved alpha bytes SHA-256 | Studio PNG SHA-256 |
|---|---|---|---|---|
| compact.png | 086-compact.png | b665e6db3176de461fa25d576a908bc61f2bdf1e61cad96356353f3f5269d098 | 36b2ff37c1fc17619cffa2b5ca2830428404d2caacfda0d6243cfd3d83b9328e | 92ad6cc42cadda66ee451e14774ff5093d26d963d6dc52e396a2b805de3bb76e |
| track.png | 086-track.png | 3e0dc1caf9cc71b76af518523415dc4a5d6c2fc5145e76fd2364182ff238b2f2 | ee99301d78e8cbb8cca1885b450a06ceaa26b663284d9e01736db49435bd37f1 | 89ba3945af9250f4cd4a3fb493691ff0aa3848c46d17e19f92e7edf08c79161f |
| music.png | 089-playing.png | 252d14221f50a1ad02661bf2800922faefb6acafcb073d698fdb9bc88dc293e0 | 1d793e743cc30727f39ba8d89838c16726b90670cb7808e0b45c051b62c30dcd | cb37afb0c232aaa30c4e7e23897cead6f365f59ecc6413c2e564114b047d1bd5 |
| pc.png | 091-pc-synthetic.png | c65baff5fd05237126f53154eee0a2fb8543be897742f2d54cfa1caa04199e85 | dbfd1783529240729dd21276b18d08742142565f2f14e08aabc98eca530c4197 | c7dccc2742946530a94e35b5313201b3ff891890f2bc573bc22ae14a631007bc |
| widgets.png | 093-widget-catalog.png | bcd60e9bc73c021a767b751d359367a897df575466e9fecc3fdd0b36cb1c8289 | a4ccdb3c87ca076daf15cc0dbff8a9adda753bbecf6b16eb90f000d955c8a56a | cc77546dfb635c2eb455599dadbf3b9e8c6007ccec40081876f38922c9a9edd1 |
| timer.png | 097-timer.png | 998b23c59f79fea08e525380b1a52d51a5dc7d2cab90c646077df7f72e4a3706 | fc87d43b56efe067b2c6010cb4ee837d09c4c882504274b93d89ab5a2e54c370 | 4e7d09ec2a8077d8e1f6b069f6a3ae6dbe8db7e9febb0e4240817520172fc9b0 |
| sound.png | 134-volume.png | 7dd7d2ddcb40832e73fbc5d9725e5a37ffc6beab4569738a002e44921bb5e5dc | 96c73fbddb08acb5eabee482744365333528d014b66ac70be48c189dd5d55f5c | ce58c53c31d2d952e5d676242171634e39ff751cc5c3739289ed5f9296a0a0ab |
| home-aurora.png | look-aurora.png | 39fb6b08c852519bbdf3f9de9d7e7dfbcef264e0f4e91d4b4780277de7980629 | 1d03b1305dbc64917f4dd4e13e19b523a6b52c6020b97cd0b17c814e4d70137a | 16b9fa6eca1498b6ae9b2d8dd62afccedd5481feb3e290d6c9316c29fca1f25f |
| home-sakura.png | look-sakura.png | 336206efb19ea9a310d9ea9b4e1ff18175ed3db4a9baaab385c84541366e83cb | 1d03b1305dbc64917f4dd4e13e19b523a6b52c6020b97cd0b17c814e4d70137a | 7204d866d68d3fc84b858e32022512a9ae2801e5cb94657ca2640b1f024fb40b |
| home-ocean.png | look-ocean.png | c4b3314deb0425e6edb7930dac518cc436c61142ad4cd3ef3238458a996c0e78 | 1d03b1305dbc64917f4dd4e13e19b523a6b52c6020b97cd0b17c814e4d70137a | 58459a66b3314b0e0188334d39d17dbaad031a76ca0743d635ae60820e36de2c |
| home-obsidian.png | look-obsidian.png | 36894274ce4054c736545fcdb9ae959a940eae1d0b627bb95a5896abfa50e93d | 1d03b1305dbc64917f4dd4e13e19b523a6b52c6020b97cd0b17c814e4d70137a | 4558b14e0f03e4796e0011c0ff7d164e27d89f436d935a2615d9032a3079e67a |
| home-pure.png | look-pure.png | bb690814398561d32cfd95ed2864a21324153805a97ceea29b2e55425089f3f2 | 1d03b1305dbc64917f4dd4e13e19b523a6b52c6020b97cd0b17c814e4d70137a | 9c6439f823a269b97cf6ad6edb83fdeaa145801c1017e2190073956c1878cbfe |
