# Changelog

## [1.30.6](https://github.com/sondresjolyst/altinnendata-api/compare/v1.30.5...v1.30.6) (2027-01-02)


### Dependencies

* **nuget:** bump SjolystInnovation.AppKit.Hosting to 2.0.3 ([#306](https://github.com/sondresjolyst/altinnendata-api/issues/306)) ([9da5690](https://github.com/sondresjolyst/altinnendata-api/commit/9da5690a8ed9cb90a4e64004d20695bb04e6405f))

## [1.30.5](https://github.com/sondresjolyst/altinnendata-api/compare/v1.30.4...v1.30.5) (2027-01-01)


### Bug Fixes

* **components:** fold manufacturer names with pg_c_utf8 in the unique index ([#301](https://github.com/sondresjolyst/altinnendata-api/issues/301)) ([fc60f8c](https://github.com/sondresjolyst/altinnendata-api/commit/fc60f8c131170d41ebc4941b2caabf954ad86084)), closes [#296](https://github.com/sondresjolyst/altinnendata-api/issues/296)

## [1.30.4](https://github.com/sondresjolyst/altinnendata-api/compare/v1.30.3...v1.30.4) (2027-01-01)


### Bug Fixes

* **components:** compare manufacturer names with pg_c_utf8 case folding ([#300](https://github.com/sondresjolyst/altinnendata-api/issues/300)) ([9c5a28f](https://github.com/sondresjolyst/altinnendata-api/commit/9c5a28f73b8e46138884e6218692a957ab93e326)), closes [#296](https://github.com/sondresjolyst/altinnendata-api/issues/296)
* **parts:** make the part name index ignore case and missing manufacturers ([#295](https://github.com/sondresjolyst/altinnendata-api/issues/295)) ([4cf8113](https://github.com/sondresjolyst/altinnendata-api/commit/4cf811385ca91de31bc328ef07bcd76bbc3f4ca8)), closes [#263](https://github.com/sondresjolyst/altinnendata-api/issues/263) [#296](https://github.com/sondresjolyst/altinnendata-api/issues/296)

## [1.30.3](https://github.com/sondresjolyst/altinnendata-api/compare/v1.30.2...v1.30.3) (2027-01-01)


### Bug Fixes

* **images:** move to Storage.Images 3.0.1 ([#298](https://github.com/sondresjolyst/altinnendata-api/issues/298)) ([0ba2a97](https://github.com/sondresjolyst/altinnendata-api/commit/0ba2a9750628131244f112ecb5978344cd342f8e))

## [1.30.2](https://github.com/sondresjolyst/altinnendata-api/compare/v1.30.1...v1.30.2) (2027-01-01)


### Bug Fixes

* **images:** move to Storage.Images 3.0.0 with unique rendition index ([#294](https://github.com/sondresjolyst/altinnendata-api/issues/294)) ([47b80b5](https://github.com/sondresjolyst/altinnendata-api/commit/47b80b524406ba7825f17c6304b4384bb6fc8f4b))

## [1.30.1](https://github.com/sondresjolyst/altinnendata-api/compare/v1.30.0...v1.30.1) (2027-01-01)


### Bug Fixes

* **deps:** update appkit hosting to 2.0.2 ([#292](https://github.com/sondresjolyst/altinnendata-api/issues/292)) ([ab6a09c](https://github.com/sondresjolyst/altinnendata-api/commit/ab6a09c54953f2c1d57c941ef2b21745024fd062))
* **shop:** send the expired payment link email once ([#288](https://github.com/sondresjolyst/altinnendata-api/issues/288)) ([53f4728](https://github.com/sondresjolyst/altinnendata-api/commit/53f4728c3d9c6c7eb7768fd204eb2c961412042d))
* **startup:** run the startup seeds under an advisory lock ([#291](https://github.com/sondresjolyst/altinnendata-api/issues/291)) ([b441c7b](https://github.com/sondresjolyst/altinnendata-api/commit/b441c7b20e5d8316e3427c1c1a274ae92b17314d))

## [1.30.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.29.0...v1.30.0) (2026-12-31)


### Features

* **contact:** store where the customer heard about us ([#281](https://github.com/sondresjolyst/altinnendata-api/issues/281)) ([4c75285](https://github.com/sondresjolyst/altinnendata-api/commit/4c752855a87782f5f28acb35e61192d122ff6c85))

## [1.29.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.28.1...v1.29.0) (2026-12-31)


### Features

* **marketing:** send purchases to Google Analytics from the server ([#279](https://github.com/sondresjolyst/altinnendata-api/issues/279)) ([3d7858a](https://github.com/sondresjolyst/altinnendata-api/commit/3d7858a502dd0e1d97dcab6956d998fe7803d32f))


### Bug Fixes

* **components:** return 409 for duplicate category, condition and manufacturer keys ([#274](https://github.com/sondresjolyst/altinnendata-api/issues/274)) ([6aa3b43](https://github.com/sondresjolyst/altinnendata-api/commit/6aa3b4322ba1d3876890f7293b68c0b4a2700089))
* **mcp:** check the image URL host without stripping brackets ([#277](https://github.com/sondresjolyst/altinnendata-api/issues/277)) ([bca59de](https://github.com/sondresjolyst/altinnendata-api/commit/bca59de9b0b37e16844846e7030a8d58ecaf3855))

## [1.28.1](https://github.com/sondresjolyst/altinnendata-api/compare/v1.28.0...v1.28.1) (2026-12-29)


### Bug Fixes

* **deps:** update AppKit.Storage.Images to 2.1.0 ([#269](https://github.com/sondresjolyst/altinnendata-api/issues/269)) ([10cac11](https://github.com/sondresjolyst/altinnendata-api/commit/10cac1160b3a8f0a1e49e6374b51b7668e972524))

## [1.28.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.27.2...v1.28.0) (2026-12-28)


### Features

* **settings:** store the company country ([#268](https://github.com/sondresjolyst/altinnendata-api/issues/268)) ([0c09f33](https://github.com/sondresjolyst/altinnendata-api/commit/0c09f3371b32cbf4e3ba8c3397f8b26a3906b7f5))


### Dependencies

* **docker:** update mcr.microsoft.com/dotnet/aspnet from 5cc5fe8 to 7307feb ([a71baa2](https://github.com/sondresjolyst/altinnendata-api/commit/a71baa22cfd62213faf1b05f05a85257c35fbd6d))
* **docker:** update mcr.microsoft.com/dotnet/sdk from 2a66030 to d50f6bd ([a71baa2](https://github.com/sondresjolyst/altinnendata-api/commit/a71baa22cfd62213faf1b05f05a85257c35fbd6d))
* **nuget:** update Mapster from 10.0.14 to 10.0.15 ([8e2b873](https://github.com/sondresjolyst/altinnendata-api/commit/8e2b8732db5f63bf7f58b69572c77d792fda3163))
* **nuget:** update Mapster.DependencyInjection from 10.0.14 to 10.0.15 ([8e2b873](https://github.com/sondresjolyst/altinnendata-api/commit/8e2b8732db5f63bf7f58b69572c77d792fda3163))
* **nuget:** update Markdig from 1.6.0 to 1.8.0 ([8e2b873](https://github.com/sondresjolyst/altinnendata-api/commit/8e2b8732db5f63bf7f58b69572c77d792fda3163))

## [1.27.2](https://github.com/sondresjolyst/altinnendata-api/compare/v1.27.1...v1.27.2) (2026-12-26)


### Bug Fixes

* **content:** read a created article or build back before the commit ([#260](https://github.com/sondresjolyst/altinnendata-api/issues/260)) ([84dde37](https://github.com/sondresjolyst/altinnendata-api/commit/84dde377d0fea50e8a3a34995a16d6140376d385))
* **parts:** answer 404 when a part is deleted during an update ([#262](https://github.com/sondresjolyst/altinnendata-api/issues/262)) ([a053309](https://github.com/sondresjolyst/altinnendata-api/commit/a0533098f0588af9c48102cd3c485bbf13368657)), closes [#258](https://github.com/sondresjolyst/altinnendata-api/issues/258)

## [1.27.1](https://github.com/sondresjolyst/altinnendata-api/compare/v1.27.0...v1.27.1) (2026-12-26)


### Bug Fixes

* **content:** return not found when a saved item is deleted before its read-back ([#257](https://github.com/sondresjolyst/altinnendata-api/issues/257)) ([bdfe626](https://github.com/sondresjolyst/altinnendata-api/commit/bdfe6266b09ba5d2cfcb30326cc08a5be36da3a6)), closes [#252](https://github.com/sondresjolyst/altinnendata-api/issues/252)

## [1.27.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.26.4...v1.27.0) (2026-12-24)


### Features

* **page-sections:** rebuild page image rows inside the sections save transaction ([#248](https://github.com/sondresjolyst/altinnendata-api/issues/248)) ([53a343f](https://github.com/sondresjolyst/altinnendata-api/commit/53a343ff78ee4b08312d5c74ffef10ee591568a6)), closes [#241](https://github.com/sondresjolyst/altinnendata-api/issues/241)
* **shop:** send order emails from a background worker ([#250](https://github.com/sondresjolyst/altinnendata-api/issues/250)) ([eaccfc3](https://github.com/sondresjolyst/altinnendata-api/commit/eaccfc3fad4bf2a6fdf2658be7f9d5199ec0573c)), closes [#171](https://github.com/sondresjolyst/altinnendata-api/issues/171)

## [1.26.4](https://github.com/sondresjolyst/altinnendata-api/compare/v1.26.3...v1.26.4) (2026-12-24)


### Bug Fixes

* **deps:** update AppKit.Storage.Images to 2.0.4 ([#246](https://github.com/sondresjolyst/altinnendata-api/issues/246)) ([dfbbd10](https://github.com/sondresjolyst/altinnendata-api/commit/dfbbd10322d41532c9d46fcd9e052b95936e2f53))

## [1.26.3](https://github.com/sondresjolyst/altinnendata-api/compare/v1.26.2...v1.26.3) (2026-12-23)


### Bug Fixes

* **deps:** update AppKit.Pdf to 2.0.4 ([#243](https://github.com/sondresjolyst/altinnendata-api/issues/243)) ([f0fb10f](https://github.com/sondresjolyst/altinnendata-api/commit/f0fb10f3092288e9a6bab19fd197d8ffda8a9698))

## [1.26.2](https://github.com/sondresjolyst/altinnendata-api/compare/v1.26.1...v1.26.2) (2026-12-23)


### Bug Fixes

* **content:** track page section images so cleanup keeps and removes them correctly ([#240](https://github.com/sondresjolyst/altinnendata-api/issues/240)) ([3eebda3](https://github.com/sondresjolyst/altinnendata-api/commit/3eebda304f76252bfae304c6392355c2db4b94b6)), closes [#212](https://github.com/sondresjolyst/altinnendata-api/issues/212)
* **deps:** update AppKit.Mcp to 0.4.0 and AppKit.Auth to 2.5.0 ([#238](https://github.com/sondresjolyst/altinnendata-api/issues/238)) ([31c400e](https://github.com/sondresjolyst/altinnendata-api/commit/31c400e3d4e338a901a111f7fdec5c1c83f359cf))

## [1.26.1](https://github.com/sondresjolyst/altinnendata-api/compare/v1.26.0...v1.26.1) (2026-12-22)


### Bug Fixes

* **logging:** log ASP.NET request lines only at warning ([#236](https://github.com/sondresjolyst/altinnendata-api/issues/236)) ([3754317](https://github.com/sondresjolyst/altinnendata-api/commit/37543172bb46d07d1df0589f2469948ea9e4a824))

## [1.26.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.25.0...v1.26.0) (2026-12-22)


### Features

* **shop:** charge VAT while VAT registered ([#234](https://github.com/sondresjolyst/altinnendata-api/issues/234)) ([5166f84](https://github.com/sondresjolyst/altinnendata-api/commit/5166f84adbc22f253c0109cbc1091f0a2f8759cb))

## [1.25.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.24.0...v1.25.0) (2026-12-21)


### Features

* **mcp:** suggest changes to published articles and FAQ items for approval ([#232](https://github.com/sondresjolyst/altinnendata-api/issues/232)) ([640b263](https://github.com/sondresjolyst/altinnendata-api/commit/640b263cd25a4229a332620fba55a07b1cc28b72))

## [1.24.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.23.0...v1.24.0) (2026-12-20)


### Features

* **mcp:** let the assistant draft computers and suggest changes for approval ([#229](https://github.com/sondresjolyst/altinnendata-api/issues/229)) ([b90337e](https://github.com/sondresjolyst/altinnendata-api/commit/b90337e641d3c566a0194b8fb51da959f665897f))


### Bug Fixes

* **builds:** keep computer suggestions for other fields pending after an approval ([#231](https://github.com/sondresjolyst/altinnendata-api/issues/231)) ([e4728d5](https://github.com/sondresjolyst/altinnendata-api/commit/e4728d5a2f6527adcbb4bd3191eead5a53b75212))

## [1.23.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.22.0...v1.23.0) (2026-12-20)


### Features

* **content:** serve an about page next to the home page sections ([#226](https://github.com/sondresjolyst/altinnendata-api/issues/226)) ([302b5aa](https://github.com/sondresjolyst/altinnendata-api/commit/302b5aacb59c9a35daef7dd64ad76fc9ad0b80e7))

## [1.22.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.21.0...v1.22.0) (2026-12-20)


### Features

* **mcp:** update AppKit.Mcp to 0.2.0 for Claude Code sign-in and describe the content tools ([#221](https://github.com/sondresjolyst/altinnendata-api/issues/221)) ([552aa2b](https://github.com/sondresjolyst/altinnendata-api/commit/552aa2bfa9b53cbf33f227e813baa96dee9b307e))


### Bug Fixes

* **mcp:** leave failed image lines out of article text ([#223](https://github.com/sondresjolyst/altinnendata-api/issues/223)) ([6c9ec64](https://github.com/sondresjolyst/altinnendata-api/commit/6c9ec6435f425610be9e10b61e1a41c40b797ec2))
* **mcp:** update AppKit.Mcp to 0.2.1 so the app's bearer scheme skips the MCP endpoint ([#224](https://github.com/sondresjolyst/altinnendata-api/issues/224)) ([b7c35fd](https://github.com/sondresjolyst/altinnendata-api/commit/b7c35fd333920a5a5233eaedddd15a8e72b5619d))

## [1.21.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.20.0...v1.21.0) (2026-12-20)


### Features

* **components:** English name and details for parts and parts list lines ([#216](https://github.com/sondresjolyst/altinnendata-api/issues/216)) ([183c8d3](https://github.com/sondresjolyst/altinnendata-api/commit/183c8d303cf809c7c7a25f441fc1b8a74906f475))
* **mcp:** connect AI assistants through MCP with content tools and version history ([#220](https://github.com/sondresjolyst/altinnendata-api/issues/220)) ([01fcf73](https://github.com/sondresjolyst/altinnendata-api/commit/01fcf738d54da650df96a3f91e155f3b9be220c1))


### Dependencies

* **docker:** update mcr.microsoft.com/dotnet/aspnet from ec42ae2 to 5cc5fe8 ([631eb71](https://github.com/sondresjolyst/altinnendata-api/commit/631eb713a97b0db5f8eb2252fce8ed62693d7efc))
* **docker:** update mcr.microsoft.com/dotnet/sdk from 6a14ece to 2a66030 ([631eb71](https://github.com/sondresjolyst/altinnendata-api/commit/631eb713a97b0db5f8eb2252fce8ed62693d7efc))

## [1.20.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.19.0...v1.20.0) (2026-12-19)


### Features

* **faq:** add FAQ items with admin endpoints ([#213](https://github.com/sondresjolyst/altinnendata-api/issues/213)) ([594fb01](https://github.com/sondresjolyst/altinnendata-api/commit/594fb01954d52633143a023abdb49d0007e159fb))

## [1.19.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.18.3...v1.19.0) (2026-12-19)


### Features

* **articles:** articles with sections and images ([#210](https://github.com/sondresjolyst/altinnendata-api/issues/210)) ([697aba7](https://github.com/sondresjolyst/altinnendata-api/commit/697aba7c22459e2e962fec19c856b7b9cc471298))

## [1.18.3](https://github.com/sondresjolyst/altinnendata-api/compare/v1.18.2...v1.18.3) (2026-12-19)


### Bug Fixes

* **builds:** scope anonymous access to public routes ([#208](https://github.com/sondresjolyst/altinnendata-api/issues/208)) ([6c784d4](https://github.com/sondresjolyst/altinnendata-api/commit/6c784d43d6712093b3a34b129e02d04792a7df90))

## [1.18.2](https://github.com/sondresjolyst/altinnendata-api/compare/v1.18.1...v1.18.2) (2026-12-18)


### Bug Fixes

* **builds:** read the build list in one query and the build graph in one snapshot ([c479507](https://github.com/sondresjolyst/altinnendata-api/commit/c479507b2e315b3a8a25374a3e1e29bbb84779d1))

## [1.18.1](https://github.com/sondresjolyst/altinnendata-api/compare/v1.18.0...v1.18.1) (2026-12-13)


### Dependencies

* **docker:** update mcr.microsoft.com/dotnet/aspnet from 529e320 to ec42ae2 ([d7cea7a](https://github.com/sondresjolyst/altinnendata-api/commit/d7cea7a6d3835ed2837dc8f1f00c09990b731f7a))
* **docker:** update mcr.microsoft.com/dotnet/sdk from df45bb8 to 6a14ece ([d7cea7a](https://github.com/sondresjolyst/altinnendata-api/commit/d7cea7a6d3835ed2837dc8f1f00c09990b731f7a))
* **nuget:** update microsoft packages to 11.0.1 ([#205](https://github.com/sondresjolyst/altinnendata-api/issues/205)) ([e7ec239](https://github.com/sondresjolyst/altinnendata-api/commit/e7ec2396c615fc0e52f23835f6e0c4d084ed0eef))
* **nuget:** update Serilog.AspNetCore from 11.0.0 to 11.0.1 ([083c255](https://github.com/sondresjolyst/altinnendata-api/commit/083c255447e900aa2aba0762404bb82674224c9d))
* **nuget:** update Serilog.Sinks.Console from 6.1.1 to 6.1.2 ([083c255](https://github.com/sondresjolyst/altinnendata-api/commit/083c255447e900aa2aba0762404bb82674224c9d))
* **nuget:** update System.IdentityModel.Tokens.Jwt from 8.23.0 to 8.25.0 ([083c255](https://github.com/sondresjolyst/altinnendata-api/commit/083c255447e900aa2aba0762404bb82674224c9d))
* **nuget:** update xunit.v3 from 4.0.3 to 4.0.4 ([083c255](https://github.com/sondresjolyst/altinnendata-api/commit/083c255447e900aa2aba0762404bb82674224c9d))

## [1.18.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.17.2...v1.18.0) (2026-12-06)


### Features

* **marketing:** add a Google Analytics measurement ID setting ([#199](https://github.com/sondresjolyst/altinnendata-api/issues/199)) ([0512b83](https://github.com/sondresjolyst/altinnendata-api/commit/0512b83a2602574f949c561702b394fd33a1c3b4))


### Dependencies

* **docker:** update mcr.microsoft.com/dotnet/aspnet from bc0d665 to ca396ec ([4f65930](https://github.com/sondresjolyst/altinnendata-api/commit/4f6593089d4b149b1d8f1138f3bbb4b268b27666))
* **docker:** update mcr.microsoft.com/dotnet/aspnet from ca396ec to 529e320 ([2a84714](https://github.com/sondresjolyst/altinnendata-api/commit/2a84714dbb36261d4376ec239b8af19d0ad29b4c))
* **docker:** update mcr.microsoft.com/dotnet/sdk from 2794448 to df45bb8 ([2a84714](https://github.com/sondresjolyst/altinnendata-api/commit/2a84714dbb36261d4376ec239b8af19d0ad29b4c))
* **docker:** update mcr.microsoft.com/dotnet/sdk from 65f3c7c to 2794448 ([4f65930](https://github.com/sondresjolyst/altinnendata-api/commit/4f6593089d4b149b1d8f1138f3bbb4b268b27666))
* **nuget:** update Testcontainers.PostgreSql from 4.16.0 to 4.17.0 ([5191c63](https://github.com/sondresjolyst/altinnendata-api/commit/5191c63edf64588b378f71fb596d4c3be554b383))

## [1.17.2](https://github.com/sondresjolyst/altinnendata-api/compare/v1.17.1...v1.17.2) (2026-11-23)


### Bug Fixes

* **db:** retry saves that postgres aborts ([#189](https://github.com/sondresjolyst/altinnendata-api/issues/189)) ([e3e089c](https://github.com/sondresjolyst/altinnendata-api/commit/e3e089cee177d00a5e6eab3495fc1677ba08d4ff))
* **shop:** end a pending order when vipps answers error code 5090 ([#192](https://github.com/sondresjolyst/altinnendata-api/issues/192)) ([9a6c870](https://github.com/sondresjolyst/altinnendata-api/commit/9a6c87030daf82681fb0fa1d01a0b5db0f769baa))
* **shop:** tell the truth when a started payment cannot be saved ([#190](https://github.com/sondresjolyst/altinnendata-api/issues/190)) ([ffddb40](https://github.com/sondresjolyst/altinnendata-api/commit/ffddb403d1b9468073f9f5fd6ecbbab5a574e5a7))


### Dependencies

* **docker:** update mcr.microsoft.com/dotnet/aspnet from bfd912c to 12b1135 ([6409f27](https://github.com/sondresjolyst/altinnendata-api/commit/6409f276cda246efc72c1ada9494754317e899f1))
* **docker:** update mcr.microsoft.com/dotnet/sdk from fe0fd4e to bef136a ([6409f27](https://github.com/sondresjolyst/altinnendata-api/commit/6409f276cda246efc72c1ada9494754317e899f1))
* **dotnet:** upgrade to .net 11 ([#188](https://github.com/sondresjolyst/altinnendata-api/issues/188)) ([61ce979](https://github.com/sondresjolyst/altinnendata-api/commit/61ce9791f6d2d33c49dc1effcaf3433ed68338ea))
* **nuget:** update Microsoft.AspNetCore.DataProtection.EntityFrameworkCore from 10.0.14 to 10.0.15 ([8a8ffdc](https://github.com/sondresjolyst/altinnendata-api/commit/8a8ffdce88caa3fb96d476828dbb36e974b5df48))
* **nuget:** update Microsoft.AspNetCore.Identity.EntityFrameworkCore from 10.0.14 to 10.0.15 ([8a8ffdc](https://github.com/sondresjolyst/altinnendata-api/commit/8a8ffdce88caa3fb96d476828dbb36e974b5df48))
* **nuget:** update Microsoft.AspNetCore.Mvc.Testing from 10.0.14 to 10.0.15 ([8a8ffdc](https://github.com/sondresjolyst/altinnendata-api/commit/8a8ffdce88caa3fb96d476828dbb36e974b5df48))
* **nuget:** update Microsoft.AspNetCore.OpenApi from 10.0.14 to 10.0.15 ([8a8ffdc](https://github.com/sondresjolyst/altinnendata-api/commit/8a8ffdce88caa3fb96d476828dbb36e974b5df48))
* **nuget:** update Microsoft.EntityFrameworkCore from 10.0.14 to 10.0.15 ([8a8ffdc](https://github.com/sondresjolyst/altinnendata-api/commit/8a8ffdce88caa3fb96d476828dbb36e974b5df48))
* **nuget:** update Microsoft.EntityFrameworkCore.Design from 10.0.14 to 10.0.15 ([8a8ffdc](https://github.com/sondresjolyst/altinnendata-api/commit/8a8ffdce88caa3fb96d476828dbb36e974b5df48))
* **nuget:** update Microsoft.EntityFrameworkCore.InMemory from 10.0.14 to 10.0.15 ([8a8ffdc](https://github.com/sondresjolyst/altinnendata-api/commit/8a8ffdce88caa3fb96d476828dbb36e974b5df48))
* **nuget:** update Microsoft.EntityFrameworkCore.Tools from 10.0.14 to 10.0.15 ([8a8ffdc](https://github.com/sondresjolyst/altinnendata-api/commit/8a8ffdce88caa3fb96d476828dbb36e974b5df48))
* **nuget:** update SjolystInnovation.AppKit.AdminStats from 1.0.1 to 1.0.2 ([420f5f2](https://github.com/sondresjolyst/altinnendata-api/commit/420f5f204543395292ff25a6ef48bb9c7bb07d57))
* **nuget:** update SjolystInnovation.AppKit.Auth from 1.1.1 to 1.1.2 ([420f5f2](https://github.com/sondresjolyst/altinnendata-api/commit/420f5f204543395292ff25a6ef48bb9c7bb07d57))
* **nuget:** update SjolystInnovation.AppKit.Consent from 1.0.1 to 1.0.2 ([420f5f2](https://github.com/sondresjolyst/altinnendata-api/commit/420f5f204543395292ff25a6ef48bb9c7bb07d57))
* **nuget:** update SjolystInnovation.AppKit.Hosting from 1.1.1 to 1.1.2 ([420f5f2](https://github.com/sondresjolyst/altinnendata-api/commit/420f5f204543395292ff25a6ef48bb9c7bb07d57))
* **nuget:** update SjolystInnovation.AppKit.Pdf from 1.1.1 to 1.1.2 ([420f5f2](https://github.com/sondresjolyst/altinnendata-api/commit/420f5f204543395292ff25a6ef48bb9c7bb07d57))
* **nuget:** update SjolystInnovation.AppKit.SiteSettings from 1.2.0 to 1.2.1 ([420f5f2](https://github.com/sondresjolyst/altinnendata-api/commit/420f5f204543395292ff25a6ef48bb9c7bb07d57))
* **nuget:** update SjolystInnovation.AppKit.Storage.Images from 1.0.1 to 1.0.2 ([420f5f2](https://github.com/sondresjolyst/altinnendata-api/commit/420f5f204543395292ff25a6ef48bb9c7bb07d57))
* **nuget:** update SjolystInnovation.AppKit.Vipps from 1.4.0 to 1.4.1 ([420f5f2](https://github.com/sondresjolyst/altinnendata-api/commit/420f5f204543395292ff25a6ef48bb9c7bb07d57))
* **nuget:** update xunit.v3 from 4.0.2 to 4.0.3 ([8a8ffdc](https://github.com/sondresjolyst/altinnendata-api/commit/8a8ffdce88caa3fb96d476828dbb36e974b5df48))

## [1.17.1](https://github.com/sondresjolyst/altinnendata-api/compare/v1.17.0...v1.17.1) (2026-11-15)


### Dependencies

* **docker:** update mcr.microsoft.com/dotnet/aspnet from 1a48394 to bfd912c ([43eb6cc](https://github.com/sondresjolyst/altinnendata-api/commit/43eb6cc441b12cdf7632ea1c97efdde9efe18b7d))
* **docker:** update mcr.microsoft.com/dotnet/sdk from 212fe4c to fe0fd4e ([43eb6cc](https://github.com/sondresjolyst/altinnendata-api/commit/43eb6cc441b12cdf7632ea1c97efdde9efe18b7d))
* **nuget:** update Mapster from 10.0.13 to 10.0.14 ([2a7c504](https://github.com/sondresjolyst/altinnendata-api/commit/2a7c504757a5bca64624f7706add92c954aa3c42))
* **nuget:** update Mapster.DependencyInjection from 10.0.13 to 10.0.14 ([2a7c504](https://github.com/sondresjolyst/altinnendata-api/commit/2a7c504757a5bca64624f7706add92c954aa3c42))
* **nuget:** update Markdig from 1.5.1 to 1.6.0 ([2a7c504](https://github.com/sondresjolyst/altinnendata-api/commit/2a7c504757a5bca64624f7706add92c954aa3c42))

## [1.17.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.16.0...v1.17.0) (2026-11-14)


### Features

* **marketing:** send Purchase to the Meta Conversions API and TikTok Events API ([#174](https://github.com/sondresjolyst/altinnendata-api/issues/174)) ([b6f51c1](https://github.com/sondresjolyst/altinnendata-api/commit/b6f51c1b9122cff17e669c2280bea39d846c7e10))
* **shop:** return the build price in the order status ([#172](https://github.com/sondresjolyst/altinnendata-api/issues/172)) ([a7c5f87](https://github.com/sondresjolyst/altinnendata-api/commit/a7c5f877606bf68f6451d433660cdce8acc17a86))

## [1.16.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.15.0...v1.16.0) (2026-11-14)


### Features

* **marketing:** add a TikTok Pixel ID setting ([#169](https://github.com/sondresjolyst/altinnendata-api/issues/169)) ([f88a955](https://github.com/sondresjolyst/altinnendata-api/commit/f88a95501f71174ae2471a9079a257105d023ae2))

## [1.15.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.14.4...v1.15.0) (2026-11-11)


### Features

* raise content image upload limit to 10 MB ([#167](https://github.com/sondresjolyst/altinnendata-api/issues/167)) ([ee633f8](https://github.com/sondresjolyst/altinnendata-api/commit/ee633f8ba7f9a723f79cb556be2451b9023000a1))

## [1.14.4](https://github.com/sondresjolyst/altinnendata-api/compare/v1.14.3...v1.14.4) (2026-11-08)


### Dependencies

* **docker:** update mcr.microsoft.com/dotnet/aspnet to 1a48394 ([41bd61a](https://github.com/sondresjolyst/altinnendata-api/commit/41bd61ae443152963df4f941837e93e9667778c0))
* **docker:** update mcr.microsoft.com/dotnet/sdk to 212fe4c ([41bd61a](https://github.com/sondresjolyst/altinnendata-api/commit/41bd61ae443152963df4f941837e93e9667778c0))
* **nuget:** update Markdig from 1.4.1 to 1.5.1 ([dfa1428](https://github.com/sondresjolyst/altinnendata-api/commit/dfa14280ad8f2b6d6a6170afae87838e2c37f0dd))
* **nuget:** update Microsoft.AspNetCore.DataProtection.EntityFrameworkCore from 10.0.13 to 10.0.14 ([dfa1428](https://github.com/sondresjolyst/altinnendata-api/commit/dfa14280ad8f2b6d6a6170afae87838e2c37f0dd))
* **nuget:** update Microsoft.AspNetCore.Identity.EntityFrameworkCore from 10.0.13 to 10.0.14 ([dfa1428](https://github.com/sondresjolyst/altinnendata-api/commit/dfa14280ad8f2b6d6a6170afae87838e2c37f0dd))
* **nuget:** update Microsoft.AspNetCore.Mvc.Testing from 10.0.13 to 10.0.14 ([dfa1428](https://github.com/sondresjolyst/altinnendata-api/commit/dfa14280ad8f2b6d6a6170afae87838e2c37f0dd))
* **nuget:** update Microsoft.AspNetCore.OpenApi from 10.0.13 to 10.0.14 ([dfa1428](https://github.com/sondresjolyst/altinnendata-api/commit/dfa14280ad8f2b6d6a6170afae87838e2c37f0dd))
* **nuget:** update Microsoft.EntityFrameworkCore from 10.0.13 to 10.0.14 ([dfa1428](https://github.com/sondresjolyst/altinnendata-api/commit/dfa14280ad8f2b6d6a6170afae87838e2c37f0dd))
* **nuget:** update Microsoft.EntityFrameworkCore.Design from 10.0.13 to 10.0.14 ([dfa1428](https://github.com/sondresjolyst/altinnendata-api/commit/dfa14280ad8f2b6d6a6170afae87838e2c37f0dd))
* **nuget:** update Microsoft.EntityFrameworkCore.InMemory from 10.0.13 to 10.0.14 ([dfa1428](https://github.com/sondresjolyst/altinnendata-api/commit/dfa14280ad8f2b6d6a6170afae87838e2c37f0dd))
* **nuget:** update Microsoft.EntityFrameworkCore.Tools from 10.0.13 to 10.0.14 ([dfa1428](https://github.com/sondresjolyst/altinnendata-api/commit/dfa14280ad8f2b6d6a6170afae87838e2c37f0dd))
* **nuget:** update SjolystInnovation.AppKit.Vipps from 1.3.1 to 1.4.0 ([415c594](https://github.com/sondresjolyst/altinnendata-api/commit/415c594c6e660fe65743dee8886bc33f7c8bb0b9))
* **nuget:** update Swashbuckle.AspNetCore from 10.3.0 to 10.3.1 ([dfa1428](https://github.com/sondresjolyst/altinnendata-api/commit/dfa14280ad8f2b6d6a6170afae87838e2c37f0dd))
* **nuget:** update Swashbuckle.AspNetCore.Annotations from 10.3.0 to 10.3.1 ([dfa1428](https://github.com/sondresjolyst/altinnendata-api/commit/dfa14280ad8f2b6d6a6170afae87838e2c37f0dd))

## [1.14.3](https://github.com/sondresjolyst/altinnendata-api/compare/v1.14.2...v1.14.3) (2026-10-25)


### Bug Fixes

* **shop:** date a sale for the VAT threshold by delivery or capture, whichever is first ([#153](https://github.com/sondresjolyst/altinnendata-api/issues/153)) ([b41d4ff](https://github.com/sondresjolyst/altinnendata-api/commit/b41d4fff499e6dd299084cb9b14d5e6950e31ece))

## [1.14.2](https://github.com/sondresjolyst/altinnendata-api/compare/v1.14.1...v1.14.2) (2026-10-25)


### Bug Fixes

* **contact:** log why an enquiry notice failed ([#150](https://github.com/sondresjolyst/altinnendata-api/issues/150)) ([3abd067](https://github.com/sondresjolyst/altinnendata-api/commit/3abd067acb2d423cdcff582ef3c58fd47409b9b0))

## [1.14.1](https://github.com/sondresjolyst/altinnendata-api/compare/v1.14.0...v1.14.1) (2026-10-25)


### Dependencies

* **nuget:** bump `Markdig` from 1.4.0 to 1.4.1 ([#146](https://github.com/sondresjolyst/altinnendata-api/issues/146)) ([cb0e933](https://github.com/sondresjolyst/altinnendata-api/commit/cb0e933be3817277d92647be189566fb6ec77ebc))
* **nuget:** Bump the aspnetcore group with 8 updates ([#145](https://github.com/sondresjolyst/altinnendata-api/issues/145)) ([cb9155b](https://github.com/sondresjolyst/altinnendata-api/commit/cb9155b50206c373290e54ce943f560c5bf57a63))

## [1.14.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.13.0...v1.14.0) (2026-10-24)


### Features

* add Meta Pixel ID setting, consent log and updated legal seed text ([#140](https://github.com/sondresjolyst/altinnendata-api/issues/140)) ([1ee1f13](https://github.com/sondresjolyst/altinnendata-api/commit/1ee1f13762d965711e658b778f835df4576953d8))


### Bug Fixes

* use havard@altinnendata.no as the public contact email ([#142](https://github.com/sondresjolyst/altinnendata-api/issues/142)) ([951c00c](https://github.com/sondresjolyst/altinnendata-api/commit/951c00c3b6029ead1f711cc5ffe508f0da5226a7))

## [1.13.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.12.1...v1.13.0) (2026-10-23)


### Features

* **shop:** anonymise buyer details on orders five years after the financial year ([#138](https://github.com/sondresjolyst/altinnendata-api/issues/138)) ([cd5a0f5](https://github.com/sondresjolyst/altinnendata-api/commit/cd5a0f5491e5a21877671e087fa22f514eee6dad))
* **shop:** use the withdrawal form from SjolystInnovation.AppKit.Pdf 1.1.0 ([#139](https://github.com/sondresjolyst/altinnendata-api/issues/139)) ([a25b2d8](https://github.com/sondresjolyst/altinnendata-api/commit/a25b2d8bd9d38cb631d9ef36fe4bc6c57fef3d25))


### Bug Fixes

* **time:** find the Oslo time zone by its Windows name on Windows ([#137](https://github.com/sondresjolyst/altinnendata-api/issues/137)) ([676e5ab](https://github.com/sondresjolyst/altinnendata-api/commit/676e5ab843086da6d0ab56c56addf0a955b193a2))
* **time:** load the Oslo time zone once at startup ([#135](https://github.com/sondresjolyst/altinnendata-api/issues/135)) ([75b995f](https://github.com/sondresjolyst/altinnendata-api/commit/75b995f9e3ab50b5f6004dd8b65601a1af6a17b7))

## [1.12.1](https://github.com/sondresjolyst/altinnendata-api/compare/v1.12.0...v1.12.1) (2026-10-23)


### Miscellaneous Chores

* release 1.12.1 ([#133](https://github.com/sondresjolyst/altinnendata-api/issues/133)) ([4cb5d39](https://github.com/sondresjolyst/altinnendata-api/commit/4cb5d39b48eb0012225360c7f0d4cc604bf74424))

## [1.12.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.11.0...v1.12.0) (2026-10-22)


### Features

* **contact:** store enquiries for the admin ([#128](https://github.com/sondresjolyst/altinnendata-api/issues/128)) ([cb09663](https://github.com/sondresjolyst/altinnendata-api/commit/cb09663373073e0e79ed0588db5f289f880a1a10))
* **security:** encrypt the Data Protection keys with a certificate ([#130](https://github.com/sondresjolyst/altinnendata-api/issues/130)) ([5295f19](https://github.com/sondresjolyst/altinnendata-api/commit/5295f1928de0377bde093cdf57737f26f519f6ed))

## [1.11.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.10.1...v1.11.0) (2026-10-20)


### Features

* **shop:** sell builds with Vipps from the build page ([#120](https://github.com/sondresjolyst/altinnendata-api/issues/120)) ([077edbe](https://github.com/sondresjolyst/altinnendata-api/commit/077edbe279cb98bd6af9d5142ee4cdf7b6ba0742))

## [1.10.1](https://github.com/sondresjolyst/altinnendata-api/compare/v1.10.0...v1.10.1) (2026-10-20)


### Dependencies

* **nuget:** bump `SjolystInnovation.AppKit.Hosting` from 1.0.1 to 1.0.3 ([#117](https://github.com/sondresjolyst/altinnendata-api/issues/117)) ([6df7c6b](https://github.com/sondresjolyst/altinnendata-api/commit/6df7c6bbea282a6d1210170c66d08516972744d5))

## [1.10.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.9.0...v1.10.0) (2026-10-18)


### Features

* **email:** tag Brevo emails with the app name ([#118](https://github.com/sondresjolyst/altinnendata-api/issues/118)) ([5af43dc](https://github.com/sondresjolyst/altinnendata-api/commit/5af43dc27eadca864227393be0cd42869738d74d))

## [1.9.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.8.4...v1.9.0) (2026-10-18)


### Features

* **api:** answer unreadable JSON bodies with 400 through AppKit.Hosting 1.0.1 ([#116](https://github.com/sondresjolyst/altinnendata-api/issues/116)) ([bb2cf76](https://github.com/sondresjolyst/altinnendata-api/commit/bb2cf76e3ebd8bff8c4551cbdd5f15554aa60621))
* **api:** serve roles, email stats and storage usage from the AppKit 1.0.1 packages ([#114](https://github.com/sondresjolyst/altinnendata-api/issues/114)) ([b8ce4dc](https://github.com/sondresjolyst/altinnendata-api/commit/b8ce4dc2b3cdfef995f8ad8af3ec3d6d306a7b9f))
* **auth:** end sessions at the API on logout and after a password reset ([#92](https://github.com/sondresjolyst/altinnendata-api/issues/92)) ([fbd098c](https://github.com/sondresjolyst/altinnendata-api/commit/fbd098cac0d2dd33a736b2dca6feca2ead772617))
* **auth:** send reset and invite emails through SjolystInnovation.AppKit.Auth ([#101](https://github.com/sondresjolyst/altinnendata-api/issues/101)) ([93307bb](https://github.com/sondresjolyst/altinnendata-api/commit/93307bbc3b84faa4bc5b429159f1b75b08244410))
* **auth:** serve sign-in and password reset from SjolystInnovation.AppKit.Auth ([#97](https://github.com/sondresjolyst/altinnendata-api/issues/97)) ([9805dc1](https://github.com/sondresjolyst/altinnendata-api/commit/9805dc136cbb8a69c5907bd84715354cb6453af1))
* **auth:** use SjolystInnovation.AppKit.Auth for Identity, bearer tokens and token cleanup ([#95](https://github.com/sondresjolyst/altinnendata-api/issues/95)) ([92cd4f6](https://github.com/sondresjolyst/altinnendata-api/commit/92cd4f60ad13bcf38ea12ce2852a90160853ad56))
* **content:** serve the home page sections from SjolystInnovation.AppKit.SiteSettings ([#108](https://github.com/sondresjolyst/altinnendata-api/issues/108)) ([a86b34b](https://github.com/sondresjolyst/altinnendata-api/commit/a86b34b174d17642ec218174b0e75ef8ed824545))
* **email:** send through SjolystInnovation.AppKit.Email instead of the Brevo SDK ([#96](https://github.com/sondresjolyst/altinnendata-api/issues/96)) ([85a26a2](https://github.com/sondresjolyst/altinnendata-api/commit/85a26a270a221a9e2e58099fe7317c3f9d98a457))
* **legal:** serve legal pages from SjolystInnovation.AppKit.SiteSettings ([#105](https://github.com/sondresjolyst/altinnendata-api/issues/105)) ([afa89e3](https://github.com/sondresjolyst/altinnendata-api/commit/afa89e3cf4caa9ca589744fab7f45dc15b658590))
* **settings:** move settings, company info and branding onto SjolystInnovation.AppKit.SiteSettings ([#103](https://github.com/sondresjolyst/altinnendata-api/issues/103)) ([79ee0b8](https://github.com/sondresjolyst/altinnendata-api/commit/79ee0b89bf0e27e7f8a8f135fe0d28c40b0aa338))
* use SjolystInnovation.AppKit.Hosting for startup and rate limiting ([#94](https://github.com/sondresjolyst/altinnendata-api/issues/94)) ([0307282](https://github.com/sondresjolyst/altinnendata-api/commit/030728229e7f35cd19afb66a7303cbccf92f672c))
* **users:** delete accounts through SjolystInnovation.AppKit.Auth ([#99](https://github.com/sondresjolyst/altinnendata-api/issues/99)) ([386fe8f](https://github.com/sondresjolyst/altinnendata-api/commit/386fe8f936e6d208499dc024797e6ac012134f5a))
* **users:** serve user admin, invites and first-admin seeding from SjolystInnovation.AppKit.Auth ([#98](https://github.com/sondresjolyst/altinnendata-api/issues/98)) ([6c86536](https://github.com/sondresjolyst/altinnendata-api/commit/6c8653683c6300711cc63e837b963a071bf8b245))


### Bug Fixes

* **branding:** check logo and icon uploads by their decoded format ([#90](https://github.com/sondresjolyst/altinnendata-api/issues/90)) ([aff419a](https://github.com/sondresjolyst/altinnendata-api/commit/aff419a3a385e610d6f3d2d4003f1fe928920436))
* evict every refresh token past the cap, not just one ([#87](https://github.com/sondresjolyst/altinnendata-api/issues/87)) ([4a5b2f3](https://github.com/sondresjolyst/altinnendata-api/commit/4a5b2f30bde49a13247e056cb10db1c13efdec5e))
* trust only configured proxies for X-Forwarded-For ([#93](https://github.com/sondresjolyst/altinnendata-api/issues/93)) ([b0e2728](https://github.com/sondresjolyst/altinnendata-api/commit/b0e272876f279810a090dd6bbced2ae04d5561ff))


### Dependencies

* bump SjolystInnovation.AppKit.Auth to 0.8.0 ([#102](https://github.com/sondresjolyst/altinnendata-api/issues/102)) ([2455ea5](https://github.com/sondresjolyst/altinnendata-api/commit/2455ea5c604b5de663e37ef6f7a5cfaf596aa4fa))
* **nuget:** bump `Swashbuckle.AspNetCore.Annotations` from 10.2.3 to 10.3.0 ([#112](https://github.com/sondresjolyst/altinnendata-api/issues/112)) ([9e070b5](https://github.com/sondresjolyst/altinnendata-api/commit/9e070b5c74f28327b3f6920feea1badfaf32a9a0))
* **nuget:** bump `Swashbuckle.AspNetCore` from 10.2.3 to 10.3.0 ([#111](https://github.com/sondresjolyst/altinnendata-api/issues/111)) ([c3eff53](https://github.com/sondresjolyst/altinnendata-api/commit/c3eff53db94e9c96b8556fdf58a71ac1b929bc5e))
* **nuget:** bump `xunit.v3` from 4.0.1 to 4.0.2 ([#113](https://github.com/sondresjolyst/altinnendata-api/issues/113)) ([3635e8f](https://github.com/sondresjolyst/altinnendata-api/commit/3635e8f7c230aed86cbbeea2358e5c6605591921))
* **nuget:** Bump FluentValidation and FluentValidation.DependencyInjectionExtensions ([#110](https://github.com/sondresjolyst/altinnendata-api/issues/110)) ([ee2a726](https://github.com/sondresjolyst/altinnendata-api/commit/ee2a726f5c60b8d545a851a8aca484d6f5fd8fa4))
* **nuget:** Bump the skiasharp group with 2 updates ([#89](https://github.com/sondresjolyst/altinnendata-api/issues/89)) ([05522b6](https://github.com/sondresjolyst/altinnendata-api/commit/05522b6f6565f8db329907b759fdc474e37ca90a))

## [1.8.4](https://github.com/sondresjolyst/altinnendata-api/compare/v1.8.3...v1.8.4) (2026-10-04)


### Dependencies

* **nuget:** bump `Moq` from 4.20.72 to 4.21.0 ([#85](https://github.com/sondresjolyst/altinnendata-api/issues/85)) ([6d6e957](https://github.com/sondresjolyst/altinnendata-api/commit/6d6e9570f1f266d0e5f27c0488de6eac5f34f625))
* **nuget:** Bump Mapster and Mapster.DependencyInjection ([#84](https://github.com/sondresjolyst/altinnendata-api/issues/84)) ([8f29ee6](https://github.com/sondresjolyst/altinnendata-api/commit/8f29ee6cf980267362d565bbe6645ec7a01ca9e5))

## [1.8.3](https://github.com/sondresjolyst/altinnendata-api/compare/v1.8.2...v1.8.3) (2026-09-27)


### Dependencies

* **nuget:** bump `System.IdentityModel.Tokens.Jwt` from 8.22.0 to 8.23.0 ([#80](https://github.com/sondresjolyst/altinnendata-api/issues/80)) ([919f462](https://github.com/sondresjolyst/altinnendata-api/commit/919f462a21c46aee479a2726a60efca9d719e746))
* **nuget:** Bump the skiasharp group with 2 updates ([#79](https://github.com/sondresjolyst/altinnendata-api/issues/79)) ([416b9f3](https://github.com/sondresjolyst/altinnendata-api/commit/416b9f358249feef41797066e3f1b3a51e3b22b8))

## [1.8.2](https://github.com/sondresjolyst/altinnendata-api/compare/v1.8.1...v1.8.2) (2026-09-25)


### Bug Fixes

* add an anonymous health endpoint ([#76](https://github.com/sondresjolyst/altinnendata-api/issues/76)) ([d0c916a](https://github.com/sondresjolyst/altinnendata-api/commit/d0c916a7db8d036a23a82aab49b22d1ee5d291c3))

## [1.8.1](https://github.com/sondresjolyst/altinnendata-api/compare/v1.8.0...v1.8.1) (2026-09-21)


### Dependencies

* **nuget:** bump `Microsoft.AspNetCore.Authentication.JwtBearer` from 10.0.11 to 10.0.12 ([#65](https://github.com/sondresjolyst/altinnendata-api/issues/65)) ([7c4dbb4](https://github.com/sondresjolyst/altinnendata-api/commit/7c4dbb4a55e81b192e3900a6eb8631b97d13973b))
* **nuget:** bump `Microsoft.AspNetCore.OpenApi` from 10.0.11 to 10.0.12 ([#67](https://github.com/sondresjolyst/altinnendata-api/issues/67)) ([211bbd6](https://github.com/sondresjolyst/altinnendata-api/commit/211bbd68220c6c006ae21f33771be1f6552a251a))
* **nuget:** bump `Microsoft.EntityFrameworkCore` from 10.0.11 to 10.0.12 ([#68](https://github.com/sondresjolyst/altinnendata-api/issues/68)) ([97be010](https://github.com/sondresjolyst/altinnendata-api/commit/97be0109e2f84c2b74a07f90784c9639e9a91e07))
* **nuget:** bump `xunit.v3` from 4.0.0 to 4.0.1 ([#75](https://github.com/sondresjolyst/altinnendata-api/issues/75)) ([6220528](https://github.com/sondresjolyst/altinnendata-api/commit/6220528b8ef4888522db98d9ef32c1dde402c4d1))
* **nuget:** Bump Microsoft.EntityFrameworkCore.Design and Microsoft.EntityFrameworkCore.Tools ([#70](https://github.com/sondresjolyst/altinnendata-api/issues/70)) ([4e169af](https://github.com/sondresjolyst/altinnendata-api/commit/4e169afcde5fb3fccc383ae6de353afb8e3e0e49))
* **nuget:** Bump the aspnetcore group with 2 updates ([#73](https://github.com/sondresjolyst/altinnendata-api/issues/73)) ([a5ab30c](https://github.com/sondresjolyst/altinnendata-api/commit/a5ab30c3626bae0516f1fea157555e7f14716bd9))
* **nuget:** Bump the skiasharp group with 2 updates ([#74](https://github.com/sondresjolyst/altinnendata-api/issues/74)) ([5e2f29e](https://github.com/sondresjolyst/altinnendata-api/commit/5e2f29e7b7b4c3d311044a4109f7753b6dd4059f))

## [1.8.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.7.1...v1.8.0) (2026-09-14)


### Features

* accept budget as a range string instead of a number ([#62](https://github.com/sondresjolyst/altinnendata-api/issues/62)) ([a37007f](https://github.com/sondresjolyst/altinnendata-api/commit/a37007fbf4acc44fa55a26311dac82a7b1ca85cb))

## [1.7.1](https://github.com/sondresjolyst/altinnendata-api/compare/v1.7.0...v1.7.1) (2026-09-13)


### Dependencies

* **nuget:** bump `SkiaSharp.NativeAssets.Linux.NoDependencies` from 4.151.1 to 4.151.2 ([#60](https://github.com/sondresjolyst/altinnendata-api/issues/60)) ([13b2aa9](https://github.com/sondresjolyst/altinnendata-api/commit/13b2aa93d642a9ecf79fe04f1773fe3f2452db09))
* **nuget:** bump `SkiaSharp` from 4.151.1 to 4.151.2 ([#59](https://github.com/sondresjolyst/altinnendata-api/issues/59)) ([d7cb7c9](https://github.com/sondresjolyst/altinnendata-api/commit/d7cb7c904ea879c48d9299c60064fa5780205161))

## [1.7.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.6.0...v1.7.0) (2026-09-11)


### Features

* add component conditions ([#56](https://github.com/sondresjolyst/altinnendata-api/issues/56)) ([0e1cee7](https://github.com/sondresjolyst/altinnendata-api/commit/0e1cee7b221ee20a29168a67d24bf5067021b4b2))

## [1.6.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.5.5...v1.6.0) (2026-09-10)


### Features

* sale dates, sales stats and build classes ([#54](https://github.com/sondresjolyst/altinnendata-api/issues/54)) ([2c8c216](https://github.com/sondresjolyst/altinnendata-api/commit/2c8c216a3e50b732bddb53c45164b15929bde696))

## [1.5.5](https://github.com/sondresjolyst/altinnendata-api/compare/v1.5.4...v1.5.5) (2026-09-06)


### Bug Fixes

* lift lockout on password reset ([#52](https://github.com/sondresjolyst/altinnendata-api/issues/52)) ([973e503](https://github.com/sondresjolyst/altinnendata-api/commit/973e503727f09354d9f48e9d9db0889f95848163))

## [1.5.4](https://github.com/sondresjolyst/altinnendata-api/compare/v1.5.3...v1.5.4) (2026-09-06)


### Dependencies

* **nuget:** bump `brevo_csharp` from 1.1.2 to 1.1.3 ([#50](https://github.com/sondresjolyst/altinnendata-api/issues/50)) ([c5af3b7](https://github.com/sondresjolyst/altinnendata-api/commit/c5af3b7e00cc74fc5dfb9a6dd3f67e796e730cb1))

## [1.5.3](https://github.com/sondresjolyst/altinnendata-api/compare/v1.5.2...v1.5.3) (2026-08-30)


### Dependencies

* **nuget:** Bump Mapster and Mapster.DependencyInjection ([#47](https://github.com/sondresjolyst/altinnendata-api/issues/47)) ([a5eb3c6](https://github.com/sondresjolyst/altinnendata-api/commit/a5eb3c6eb53c9a765c6ecc2594bc10f593a580d5))

## [1.5.2](https://github.com/sondresjolyst/altinnendata-api/compare/v1.5.1...v1.5.2) (2026-08-29)


### Dependencies

* **nuget:** bump `Microsoft.EntityFrameworkCore.InMemory` from 10.0.10 to 10.0.11 ([#38](https://github.com/sondresjolyst/altinnendata-api/issues/38)) ([9a29fa2](https://github.com/sondresjolyst/altinnendata-api/commit/9a29fa2b3918086761c2d212a1a1b39b7b2f8c3f))
* **nuget:** bump `Microsoft.Extensions.Logging.Abstractions` from 10.0.10 to 10.0.11 ([#39](https://github.com/sondresjolyst/altinnendata-api/issues/39)) ([63fa71e](https://github.com/sondresjolyst/altinnendata-api/commit/63fa71ec439de6652091713aa3ab6e98f6fdb2d4))
* **nuget:** bump `Microsoft.NET.Test.Sdk` from 18.8.1 to 18.9.0 ([#40](https://github.com/sondresjolyst/altinnendata-api/issues/40)) ([18a3ebb](https://github.com/sondresjolyst/altinnendata-api/commit/18a3ebbf764e81818457ba277f8cd7e275dbe609))
* **nuget:** bump `xunit.runner.visualstudio` from 3.1.5 to 4.0.0 ([#41](https://github.com/sondresjolyst/altinnendata-api/issues/41)) ([d966b6a](https://github.com/sondresjolyst/altinnendata-api/commit/d966b6a9f0fc9ac7822bd639adcb8563ebcc7ae6))
* **nuget:** bump `xunit.v3` from 3.2.2 to 4.0.0 ([#42](https://github.com/sondresjolyst/altinnendata-api/issues/42)) ([530220f](https://github.com/sondresjolyst/altinnendata-api/commit/530220f8691515e6cf7444bd5f1e4e4827eec454))

## [1.5.1](https://github.com/sondresjolyst/altinnendata-api/compare/v1.5.0...v1.5.1) (2026-08-24)


### Dependencies

* **github-actions:** bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.39.6 to 9.40.0 ([#28](https://github.com/sondresjolyst/altinnendata-api/issues/28)) ([856f043](https://github.com/sondresjolyst/altinnendata-api/commit/856f0433f1feeb048f429f140bd343297fb3cc9d))
* **github-actions:** bump `equinor/ops-actions/.github/workflows/release-please-manifest.yml` from 9.39.6 to 9.40.0 ([#27](https://github.com/sondresjolyst/altinnendata-api/issues/27)) ([01e5669](https://github.com/sondresjolyst/altinnendata-api/commit/01e5669aa8677b0e1f4b20beffacaa5ee685df26))
* **nuget:** bump `Microsoft.AspNetCore.Authentication.JwtBearer` from 10.0.10 to 10.0.11 ([#29](https://github.com/sondresjolyst/altinnendata-api/issues/29)) ([bfcb174](https://github.com/sondresjolyst/altinnendata-api/commit/bfcb17445cb61ee11f055d9042cfa924f9e773de))
* **nuget:** bump `Microsoft.AspNetCore.Identity.EntityFrameworkCore` from 10.0.10 to 10.0.11 ([#30](https://github.com/sondresjolyst/altinnendata-api/issues/30)) ([1e80a6c](https://github.com/sondresjolyst/altinnendata-api/commit/1e80a6cd11c493fa4453dca62af7cac84035a6e6))
* **nuget:** bump `Microsoft.AspNetCore.OpenApi` from 10.0.10 to 10.0.11 ([#31](https://github.com/sondresjolyst/altinnendata-api/issues/31)) ([c18e2a2](https://github.com/sondresjolyst/altinnendata-api/commit/c18e2a272c19a5a901e4dd0314f92de0b889db72))
* **nuget:** bump `Microsoft.EntityFrameworkCore` from 10.0.10 to 10.0.11 ([#32](https://github.com/sondresjolyst/altinnendata-api/issues/32)) ([9d851a4](https://github.com/sondresjolyst/altinnendata-api/commit/9d851a4781fc5a89595397a9d0296f5e743325a6))
* **nuget:** Bump Microsoft.EntityFrameworkCore.Design and Microsoft.EntityFrameworkCore.Tools ([#34](https://github.com/sondresjolyst/altinnendata-api/issues/34)) ([826fd36](https://github.com/sondresjolyst/altinnendata-api/commit/826fd36c04a62e42037b65f27a521abba7c5463a))

## [1.5.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.4.0...v1.5.0) (2026-08-22)


### Features

* **finn:** accept the short links the finn app produces ([#26](https://github.com/sondresjolyst/altinnendata-api/issues/26)) ([78ff083](https://github.com/sondresjolyst/altinnendata-api/commit/78ff083c8bda86d5dccab92e7bb748cb4c1fcd5c))
* **seo:** tell crawlers to leave the api host alone ([#23](https://github.com/sondresjolyst/altinnendata-api/issues/23)) ([609e356](https://github.com/sondresjolyst/altinnendata-api/commit/609e35672faae9b522709da9f6dbb61373ad4773))

## [1.4.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.3.1...v1.4.0) (2026-08-20)


### Features

* **seo:** expose company address, edit times and image sizes ([#20](https://github.com/sondresjolyst/altinnendata-api/issues/20)) ([2aaf9c6](https://github.com/sondresjolyst/altinnendata-api/commit/2aaf9c65ae246b3925cf39afa0be6cc3093fc195))

## [1.3.1](https://github.com/sondresjolyst/altinnendata-api/compare/v1.3.0...v1.3.1) (2026-08-17)


### Dependencies

* **github-actions:** bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.39.5 to 9.39.6 ([#15](https://github.com/sondresjolyst/altinnendata-api/issues/15)) ([21730e5](https://github.com/sondresjolyst/altinnendata-api/commit/21730e5618ae8bebc8f16f8ba71650f9b0af710c))
* **github-actions:** bump `equinor/ops-actions/.github/workflows/release-please-manifest.yml` from 9.39.5 to 9.39.6 ([#16](https://github.com/sondresjolyst/altinnendata-api/issues/16)) ([45e0af6](https://github.com/sondresjolyst/altinnendata-api/commit/45e0af675fdec59cf7aa245938d8071ae0eb063d))
* **nuget:** bump `SkiaSharp.NativeAssets.Linux.NoDependencies` from 4.151.0 to 4.151.1 ([#18](https://github.com/sondresjolyst/altinnendata-api/issues/18)) ([0a3f2c9](https://github.com/sondresjolyst/altinnendata-api/commit/0a3f2c90306886c3be5b43c4fa58ffbbc360b887))
* **nuget:** bump `SkiaSharp` from 4.151.0 to 4.151.1 ([#17](https://github.com/sondresjolyst/altinnendata-api/issues/17)) ([a146b71](https://github.com/sondresjolyst/altinnendata-api/commit/a146b71579b3ea7c01b4b45559416a343925e6b9))

## [1.3.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.2.0...v1.3.0) (2026-08-12)


### Features

* name and link the machine an enquiry is about ([#13](https://github.com/sondresjolyst/altinnendata-api/issues/13)) ([2dfe6f5](https://github.com/sondresjolyst/altinnendata-api/commit/2dfe6f5d1062018d489a0b743de1d2ca005eb359))

## [1.2.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.1.0...v1.2.0) (2026-08-12)


### Features

* add build gallery and FINN import ([#11](https://github.com/sondresjolyst/altinnendata-api/issues/11)) ([d199cdd](https://github.com/sondresjolyst/altinnendata-api/commit/d199cdd29dbbefb30a31c4873e50c5b5909b9cfb))

## [1.1.0](https://github.com/sondresjolyst/altinnendata-api/compare/v1.0.1...v1.1.0) (2026-08-11)


### Features

* link password emails back to the site ([#10](https://github.com/sondresjolyst/altinnendata-api/issues/10)) ([795f051](https://github.com/sondresjolyst/altinnendata-api/commit/795f051a6ee821437283d9c45f8f5972f4a33a15))


### Dependencies

* **nuget:** bump `SkiaSharp` from 4.150.1 to 4.151.0 ([#3](https://github.com/sondresjolyst/altinnendata-api/issues/3)) ([7840fa5](https://github.com/sondresjolyst/altinnendata-api/commit/7840fa5aed68eeaf8220a76ecb25b298d11d7867))

## [1.0.1](https://github.com/sondresjolyst/altinnendata-api/compare/v1.0.0...v1.0.1) (2026-08-10)


### Dependencies

* **github-actions:** bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.39.2 to 9.39.5 ([#2](https://github.com/sondresjolyst/altinnendata-api/issues/2)) ([1518974](https://github.com/sondresjolyst/altinnendata-api/commit/1518974ab5d7c78798958b551c7814244e446f97))
* **github-actions:** bump `equinor/ops-actions/.github/workflows/release-please-manifest.yml` from 9.39.2 to 9.39.5 ([#1](https://github.com/sondresjolyst/altinnendata-api/issues/1)) ([ffdfad0](https://github.com/sondresjolyst/altinnendata-api/commit/ffdfad0e18cf9f7f6cd7ad94cb68d896f8d2df62))
* **nuget:** bump `SkiaSharp.NativeAssets.Linux.NoDependencies` from 4.150.0 to 4.151.0 ([#4](https://github.com/sondresjolyst/altinnendata-api/issues/4)) ([07491e5](https://github.com/sondresjolyst/altinnendata-api/commit/07491e5e43a3305de594e781f48298bbe4071bc7))
* **nuget:** bump `System.IdentityModel.Tokens.Jwt` from 8.19.2 to 8.22.0 ([#5](https://github.com/sondresjolyst/altinnendata-api/issues/5)) ([548d144](https://github.com/sondresjolyst/altinnendata-api/commit/548d1443b0bf4a1a36cc9265fc963e311fef5429))

## 1.0.0 (2026-08-10)


### Features

* initial altinnendata api ([d1e4ba6](https://github.com/sondresjolyst/altinnendata-api/commit/d1e4ba62963b2d08d934ca9377aefb7ffac7bc3f))

## Changelog
