window.BENCHMARK_DATA = {
  "lastUpdate": 1798354934013,
  "repoUrl": "https://github.com/Chris-Wolfgang/Enterprise-Service-Bus-Demo",
  "entries": {
    "Mutation score": [
      {
        "commit": {
          "author": {
            "name": "Chris Wolfgang",
            "username": "Chris-Wolfgang",
            "email": "210299580+Chris-Wolfgang@users.noreply.github.com"
          },
          "committer": {
            "name": "GitHub",
            "username": "web-flow",
            "email": "noreply@github.com"
          },
          "id": "76fe1d29fbd50072999ebe836ba94923a7e33e07",
          "message": "fix(scripts): security-alerts updates the open summary issue instead of filing a new one (#158)\n\nGet-TrackedIssues keyed each marker to the LAST issue in the listing. The REST\nissues listing (state=all) is newest first, so with a closed old summary and an\nopen newer one the map kept the CLOSED issue, and every weekly run filed a\nduplicate summary issue. Prefer the OPEN issue for a marker, and between two of\nthe same state the higher number. Port of Chris-Wolfgang/repo-template#719.\n\nCo-authored-by: Claude Opus 5.5 <noreply@anthropic.com>",
          "timestamp": "2026-10-15T17:38:27Z",
          "url": "https://github.com/Chris-Wolfgang/Enterprise-Service-Bus-Demo/commit/76fe1d29fbd50072999ebe836ba94923a7e33e07"
        },
        "date": 1792306625151,
        "tool": "customBiggerIsBetter",
        "benches": [
          {
            "name": "Mutation score (tests/EsbDemo.Core.Tests.Unit (defaults))",
            "value": 100,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Tests.Fuzz (defaults))",
            "value": 5.38,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Web.Tests.Unit (defaults))",
            "value": 62.6,
            "unit": "%"
          }
        ]
      },
      {
        "commit": {
          "author": {
            "name": "Chris Wolfgang",
            "username": "Chris-Wolfgang",
            "email": "210299580+Chris-Wolfgang@users.noreply.github.com"
          },
          "committer": {
            "name": "GitHub",
            "username": "web-flow",
            "email": "noreply@github.com"
          },
          "id": "d127cbdd8b4ddbbc84fa2c0412d43a80975d4893",
          "message": "changelog: add the missing fragment for #188's dependency bumps (#217)\n\n#188 changed src/ but merged without a changelog fragment.\n\nCo-authored-by: Claude Opus 5.5 <noreply@anthropic.com>",
          "timestamp": "2026-11-04T18:36:43Z",
          "url": "https://github.com/Chris-Wolfgang/Enterprise-Service-Bus-Demo/commit/d127cbdd8b4ddbbc84fa2c0412d43a80975d4893"
        },
        "date": 1794144592067,
        "tool": "customBiggerIsBetter",
        "benches": [
          {
            "name": "Mutation score (tests/EsbDemo.Core.Tests.Unit (defaults))",
            "value": 100,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Tests.Fuzz (defaults))",
            "value": 5.38,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Web.Tests.Unit (defaults))",
            "value": 62.47,
            "unit": "%"
          }
        ]
      },
      {
        "commit": {
          "author": {
            "name": "Chris Wolfgang",
            "username": "Chris-Wolfgang",
            "email": "210299580+Chris-Wolfgang@users.noreply.github.com"
          },
          "committer": {
            "name": "GitHub",
            "username": "web-flow",
            "email": "noreply@github.com"
          },
          "id": "11c52cfe85bfc30ef6c4590690154ead1753bf41",
          "message": "build: test EsbDemo.Core on net11.0 and pin the SDK to 11.0 (#246)\n\n- tests/EsbDemo.Core.Tests.Unit: append net11.0 to TargetFrameworks (one\n  line) with the same package set as net10.0 (xunit 2.9.3, runner 3.1.5,\n  Test.Sdk 18.0.1, coverlet 10.1.0).\n- global.json: 10.0.100 -> 11.0.100, rollForward latestFeature. SDK 10\n  cannot build a net11.0 TFM (NETSDK1045); repo-template#831 names this\n  per-repo bump as the net11.0 issue's job.\n\nRefs #227.\n\nCo-authored-by: Claude Opus 5.5 <noreply@anthropic.com>",
          "timestamp": "2026-11-14T14:29:21Z",
          "url": "https://github.com/Chris-Wolfgang/Enterprise-Service-Bus-Demo/commit/11c52cfe85bfc30ef6c4590690154ead1753bf41"
        },
        "date": 1794750101320,
        "tool": "customBiggerIsBetter",
        "benches": [
          {
            "name": "Mutation score (tests/EsbDemo.Core.Tests.Unit (defaults))",
            "value": 100,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Tests.Fuzz (defaults))",
            "value": 0,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Web.Tests.Unit (defaults))",
            "value": 0,
            "unit": "%"
          }
        ]
      },
      {
        "commit": {
          "author": {
            "name": "Chris Wolfgang",
            "username": "Chris-Wolfgang",
            "email": "210299580+Chris-Wolfgang@users.noreply.github.com"
          },
          "committer": {
            "name": "GitHub",
            "username": "web-flow",
            "email": "noreply@github.com"
          },
          "id": "d25ccdd956b4060f554c1408e08a6e9cc3de53f8",
          "message": "fix(web): observe Home's monitor refresh instead of discarding it (#268)\n\nOnMonitorChanged dropped the task InvokeAsync returned, so a JS interop\nfault (for example on a disconnected circuit) was never observed.\nRefreshAsync awaits it, ignores JSDisconnectedException and\nOperationCanceledException, and logs anything else through ILogger<Home>.\n\nCloses #260\n\nCo-authored-by: Claude Opus 5.5 <noreply@anthropic.com>",
          "timestamp": "2026-11-21T01:53:09Z",
          "url": "https://github.com/Chris-Wolfgang/Enterprise-Service-Bus-Demo/commit/d25ccdd956b4060f554c1408e08a6e9cc3de53f8"
        },
        "date": 1795357018138,
        "tool": "customBiggerIsBetter",
        "benches": [
          {
            "name": "Mutation score (tests/EsbDemo.Core.Tests.Unit (defaults))",
            "value": 100,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Tests.Fuzz (defaults))",
            "value": 0,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Web.Tests.Unit (defaults))",
            "value": 0,
            "unit": "%"
          }
        ]
      },
      {
        "commit": {
          "author": {
            "name": "dependabot[bot]",
            "username": "dependabot[bot]",
            "email": "49699333+dependabot[bot]@users.noreply.github.com"
          },
          "committer": {
            "name": "GitHub",
            "username": "web-flow",
            "email": "noreply@github.com"
          },
          "id": "ef749b465212874d0b99e3221a0e4744ed638f79",
          "message": "Bump the dotnet-dependencies group with 7 updates (#273)\n\nBumps cyclonedx from 6.3.1 to 6.3.2\nBumps dotnet-reportgenerator-globaltool from 5.6.0 to 5.6.1\nBumps jetbrains.resharper.globaltools from 2026.3.0 to 2026.3.0.2\nBumps Meziantou.Analyzer from 3.0.341 to 3.0.342\nBumps Microsoft.Extensions.Diagnostics.Testing from 11.0.0 to 11.0.1\nBumps Microsoft.Extensions.TimeProvider.Testing from 11.0.0 to 11.0.1\nBumps SonarAnalyzer.CSharp from 10.36.0.15337 to 10.37.0.15768\n\n---\nupdated-dependencies:\n- dependency-name: cyclonedx\n  dependency-version: 6.3.2\n  dependency-type: direct:production\n  update-type: version-update:semver-patch\n  dependency-group: dotnet-dependencies\n- dependency-name: dotnet-reportgenerator-globaltool\n  dependency-version: 5.6.1\n  dependency-type: direct:production\n  update-type: version-update:semver-patch\n  dependency-group: dotnet-dependencies\n- dependency-name: jetbrains.resharper.globaltools\n  dependency-version: 2026.3.0.2\n  dependency-type: direct:production\n  update-type: version-update:semver-patch\n  dependency-group: dotnet-dependencies\n- dependency-name: Meziantou.Analyzer\n  dependency-version: 3.0.342\n  dependency-type: direct:production\n  update-type: version-update:semver-patch\n  dependency-group: dotnet-dependencies\n- dependency-name: Microsoft.Extensions.Diagnostics.Testing\n  dependency-version: 11.0.1\n  dependency-type: direct:production\n  update-type: version-update:semver-patch\n  dependency-group: dotnet-dependencies\n- dependency-name: Microsoft.Extensions.TimeProvider.Testing\n  dependency-version: 11.0.1\n  dependency-type: direct:production\n  update-type: version-update:semver-patch\n  dependency-group: dotnet-dependencies\n- dependency-name: Microsoft.Extensions.TimeProvider.Testing\n  dependency-version: 11.0.1\n  dependency-type: direct:production\n  update-type: version-update:semver-patch\n  dependency-group: dotnet-dependencies\n- dependency-name: SonarAnalyzer.CSharp\n  dependency-version: 10.37.0.15768\n  dependency-type: direct:production\n  update-type: version-update:semver-minor\n  dependency-group: dotnet-dependencies\n...\n\nSigned-off-by: dependabot[bot] <support@github.com>\nCo-authored-by: dependabot[bot] <49699333+dependabot[bot]@users.noreply.github.com>\nCo-authored-by: Chris Wolfgang <210299580+Chris-Wolfgang@users.noreply.github.com>",
          "timestamp": "2026-11-28T02:19:52Z",
          "url": "https://github.com/Chris-Wolfgang/Enterprise-Service-Bus-Demo/commit/ef749b465212874d0b99e3221a0e4744ed638f79"
        },
        "date": 1795933104375,
        "tool": "customBiggerIsBetter",
        "benches": [
          {
            "name": "Mutation score (tests/EsbDemo.Core.Tests.Unit (defaults))",
            "value": 100,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Tests.Fuzz (defaults))",
            "value": 0,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Web.Tests.Unit (defaults))",
            "value": 0,
            "unit": "%"
          }
        ]
      },
      {
        "commit": {
          "author": {
            "name": "Chris Wolfgang",
            "username": "Chris-Wolfgang",
            "email": "210299580+Chris-Wolfgang@users.noreply.github.com"
          },
          "committer": {
            "name": "GitHub",
            "username": "web-flow",
            "email": "noreply@github.com"
          },
          "id": "c83a780a9370d05c128cafb821030385a3f065c8",
          "message": "build(deps): bump the net8.0+ xunit.runner.visualstudio refs to 4.0.2 (#299)\n\nHand bump (Dependabot cannot offer it: the Core test project also\ntargets .NET Framework). Older-slot pins untouched.\n\nCo-authored-by: Claude Opus 5.5 <noreply@anthropic.com>",
          "timestamp": "2026-12-05T16:14:48Z",
          "url": "https://github.com/Chris-Wolfgang/Enterprise-Service-Bus-Demo/commit/c83a780a9370d05c128cafb821030385a3f065c8"
        },
        "date": 1796539796883,
        "tool": "customBiggerIsBetter",
        "benches": [
          {
            "name": "Mutation score (tests/EsbDemo.Core.Tests.Unit (defaults))",
            "value": 100,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Tests.Fuzz (defaults))",
            "value": 6.39,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Web.Tests.Unit (defaults))",
            "value": 64.81,
            "unit": "%"
          }
        ]
      },
      {
        "commit": {
          "author": {
            "name": "Chris Wolfgang",
            "username": "Chris-Wolfgang",
            "email": "210299580+Chris-Wolfgang@users.noreply.github.com"
          },
          "committer": {
            "name": "GitHub",
            "username": "web-flow",
            "email": "noreply@github.com"
          },
          "id": "7b5c02f76eae0262db8dff3e81552b31201ba95c",
          "message": "refactor(bus): expose MonitorService snapshots as methods (S2365) (#309)\n\nEntries, Accounts and KnownAccounts each copied the log or account set\non every read, which InspectCode flags as S2365 (properties should not\nmake collection copies). They are now GetEntries(), GetAccounts() and\nGetKnownAccounts(); callers and tests updated.\n\nCo-authored-by: Claude Opus 5.5 <noreply@anthropic.com>",
          "timestamp": "2026-12-12T16:44:24Z",
          "url": "https://github.com/Chris-Wolfgang/Enterprise-Service-Bus-Demo/commit/7b5c02f76eae0262db8dff3e81552b31201ba95c"
        },
        "date": 1797144795430,
        "tool": "customBiggerIsBetter",
        "benches": [
          {
            "name": "Mutation score (tests/EsbDemo.Core.Tests.Unit (defaults))",
            "value": 100,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Tests.Fuzz (defaults))",
            "value": 6.39,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Web.Tests.Unit (defaults))",
            "value": 64.81,
            "unit": "%"
          }
        ]
      },
      {
        "commit": {
          "author": {
            "name": "Chris Wolfgang",
            "username": "Chris-Wolfgang",
            "email": "210299580+Chris-Wolfgang@users.noreply.github.com"
          },
          "committer": {
            "name": "GitHub",
            "username": "web-flow",
            "email": "noreply@github.com"
          },
          "id": "f3811148b6528920dda9213eb2ab8db45f4be1ee",
          "message": "docs(release): document LICENSE, notices and the SBOM in each app release (#330) (#370)\n\nRELEASE-WORKFLOW-SETUP.md and REPRODUCIBLE-BUILD.md now describe what\nrelease.yaml ships since the previous commit in this stack: LICENSE and\nTHIRD-PARTY-NOTICES.md inside every app zip, a CycloneDX SBOM per zip as\na release asset (attested, listed in SHA256SUMS.txt for download\nintegrity, not part of a rebuild comparison), and the two extra rebuild\ncommands a verifier runs so the rebuilt tree matches the shipped one.\n\nAdds a changelog fragment for the release-contents change.\n\nCo-authored-by: Claude Opus 5.5 <noreply@anthropic.com>",
          "timestamp": "2026-12-18T23:21:37Z",
          "url": "https://github.com/Chris-Wolfgang/Enterprise-Service-Bus-Demo/commit/f3811148b6528920dda9213eb2ab8db45f4be1ee"
        },
        "date": 1797748680494,
        "tool": "customBiggerIsBetter",
        "benches": [
          {
            "name": "Mutation score (tests/EsbDemo.Core.Tests.Unit)",
            "value": 100,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Web.Tests.Unit)",
            "value": 68.09,
            "unit": "%"
          }
        ]
      },
      {
        "commit": {
          "author": {
            "name": "Chris Wolfgang",
            "username": "Chris-Wolfgang",
            "email": "210299580+Chris-Wolfgang@users.noreply.github.com"
          },
          "committer": {
            "name": "GitHub",
            "username": "web-flow",
            "email": "noreply@github.com"
          },
          "id": "712927eb2fb10b74ebc960c32affa22cd0119785",
          "message": "fix: count a topic deleted from the Kafka broker as empty in the backlog (#400) (#401)\n\nThe offset lookup failed for all of an app's topics when the broker no longer had\none of them, after retrying until the startup timeout. A deleted topic is now\nleft out at once, and the app's other topics still count. A replay still fails\nwhen a topic is gone.\n\nCloses #400\n\nCo-authored-by: Claude Opus 5.6 <noreply@anthropic.com>",
          "timestamp": "2026-12-26T22:54:14Z",
          "url": "https://github.com/Chris-Wolfgang/Enterprise-Service-Bus-Demo/commit/712927eb2fb10b74ebc960c32affa22cd0119785"
        },
        "date": 1798354931342,
        "tool": "customBiggerIsBetter",
        "benches": [
          {
            "name": "Mutation score (tests/EsbDemo.Core.Tests.Unit)",
            "value": 100,
            "unit": "%"
          },
          {
            "name": "Mutation score (tests/EsbDemo.Web.Tests.Unit)",
            "value": 66.67,
            "unit": "%"
          }
        ]
      }
    ]
  }
}