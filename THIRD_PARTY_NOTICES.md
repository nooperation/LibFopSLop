# Third-Party Notices

## Second Life Viewer source code

LibFopSLop is an independent .NET implementation of the Second Life protocol and a companion
viewer. Its protocol layouts, rendering behavior, avatar and object handling, camera and input
bindings, environment processing, and diagnostics are based on and, in places, ported from the
official **Second Life Viewer** source code.

- **Project:** Second Life Viewer
- **Source:** https://github.com/secondlife/viewer
- **Copyright:** Copyright (C) 2010 Linden Research, Inc.
- **License:** GNU Lesser General Public License, version 2.1 (LGPL-2.1)
  <https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html>

Portions of this repository that are derived from the Second Life Viewer remain subject to the
LGPL-2.1. If you redistribute this project or binaries built from it, include a copy of the
LGPL-2.1 license text and preserve the applicable copyright and license notices. The upstream
project's source files remain the canonical reference for their licensed behavior.

This project is not affiliated with, sponsored by, or endorsed by Linden Research, Inc.

## Viewer character assets

The files under `LibFopSLop.Viewer/Character/Assets/` are the Second Life avatar character data from the official
viewer source tree (`newview/character`):

- `avatar_skeleton.xml` - joint hierarchy, pivots, collision volumes and attachment points
- `avatar_lad.xml` - visual parameters, skeletal distortions, morph targets, layers and drivers
- `avatar_*.llm` - Linden Binary Mesh base bodies and LODs
- `Layers/*.tga` - the monochrome alpha masks referenced by `avatar_lad.xml` layer parameters

They were copied without modification. The viewer source distributes these files with the
GNU Lesser General Public License, version 2.1. A copy of that license is included at
`LibFopSLop.Viewer/Character/Assets/COPYING-LGPL-2.1.txt`.

Copyright (C) 2001-2025 Linden Research, Inc. All rights reserved except as licensed.

These assets are data from the viewer distribution, not code from this project. Code in
`LibFopSLop.Viewer/Character` that reads them is a clean-room C# implementation of the documented file
formats.

Other viewer data files copied unmodified under the same terms: the terrain alpha ramp
`LibFopSLop.Viewer/Shaders/alpha_gradient_2d.bin` and the default particle texture (`pixiesmall.j2c`)
embedded as base64 in `LibFopSLop.Viewer/World/WorldDefaultParticleTexture.cs`, and the script error icon
`LibFopSLop.Viewer/World/Assets/script_error.j2c` and the voice dot textures `voice_meter_dot.j2c` and
`voice_meter_rings.j2c` in the same folder (from `newview/skins/default/textures`, embedded resources).
The `ATTACH_*` attachment location display strings in `LibFopSLop.Viewer/Services/AttachmentLocationNames.cs`
are copied from `newview/skins/default/xui/en/strings.xml` under the same terms. The default chat auto-replace
lists `LibFopSLop.Viewer/Services/Assets/autoreplace.xml` are `newview/app_settings/autoreplace.xml`, copied
unmodified under the same terms (an embedded resource).

## SMAA anti-aliasing

The SMAA (Subpixel Morphological Anti-Aliasing) shaders and lookup tables in
`LibFopSLop.Viewer/Shaders` are ported from the secondlife/viewer SMAA integration
(`indra/newview/app_settings/shaders/class1/deferred/SMAA*.glsl`,
`indra/newview/SMAAAreaTex.h` and `indra/newview/SMAASearchTex.h`; Copyright (C) 2024 Linden
Research, Inc., LGPL-2.1) and from the original SMAA implementation:

- **Copyright (C) 2013 Jorge Jimenez (jorge@iryoku.com)**
- **Copyright (C) 2013 Jose I. Echevarria (joseignacioechevarria@gmail.com)**
- **Copyright (C) 2013 Belen Masia (bmasia@unizar.es)**
- **Copyright (C) 2013 Fernando Navarro (fernandn@microsoft.com)**
- **Copyright (C) 2013 Diego Gutierrez (diegog@unizar.es)**

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction,
including without limitation the rights to use, copy, modify, merge, publish, distribute,
sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or
substantial portions of the Software. As clarification, there is no requirement that the copyright
notice and permission be included in binary distributions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT
NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES
OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## OpenJPEG

`LibFopSLop.Jpeg2000` is a C# port of the OpenJPEG JPEG 2000 decoder
(https://github.com/uclouvain/openjpeg, pinned commit recorded in `docs/jpeg2000-upstream.md`),
distributed under the 2-clause BSD license:

```
/*
 * The copyright in this software is being made available under the 2-clauses 
 * BSD License, included below. This software may be subject to other third 
 * party and contributor rights, including patent rights, and no such rights
 * are granted under this license.
 *
 * Copyright (c) 2002-2014, Universite catholique de Louvain (UCL), Belgium
 * Copyright (c) 2002-2014, Professor Benoit Macq
 * Copyright (c) 2003-2014, Antonin Descampe
 * Copyright (c) 2003-2009, Francois-Olivier Devaux
 * Copyright (c) 2005, Herve Drolon, FreeImage Team
 * Copyright (c) 2002-2003, Yannick Verschueren
 * Copyright (c) 2001-2003, David Janssens
 * Copyright (c) 2011-2012, Centre National d'Etudes Spatiales (CNES), France 
 * Copyright (c) 2012, CS Systemes d'Information, France
 *
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions
 * are met:
 * 1. Redistributions of source code must retain the above copyright
 *    notice, this list of conditions and the following disclaimer.
 * 2. Redistributions in binary form must reproduce the above copyright
 *    notice, this list of conditions and the following disclaimer in the
 *    documentation and/or other materials provided with the distribution.
 *
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS `AS IS'
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
 * ARE DISCLAIMED.  IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE
 * LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR
 * CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF
 * SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS
 * INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN
 * CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE)
 * ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE
 * POSSIBILITY OF SUCH DAMAGE.
 */
```

## Opus

`LibFopSLop.Opus` is a C# port of the decoder and encoder of libopus 1.6.1, "Opus Interactive Audio Codec", from the
Xiph.Org Foundation (https://downloads.xiph.org/releases/opus/opus-1.6.1.tar.gz, SHA-256
`6ffcb593207be92584df15b32466ed64bbec99109f007c82205f0194572411a1`; file map in `docs/opus-upstream.md`). Its
constant tables and analysis network weights (`CeltTables.*.cs`, `SilkTables.Data.cs`, `AnalysisTables.Data.cs`) are generated from the upstream sources by
`tools/opus-tables.py`. libopus is distributed under the 3-clause BSD license (copy in
`LibFopSLop.Opus/LICENSE-Opus.txt`):

```
Copyright 2001-2023 Xiph.Org, Skype Limited, Octasic,
                    Jean-Marc Valin, Timothy B. Terriberry,
                    CSIRO, Gregory Maxwell, Mark Borgerding,
                    Erik de Castro Lopo, Mozilla, Amazon

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions
are met:

- Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.

- Redistributions in binary form must reproduce the above copyright
notice, this list of conditions and the following disclaimer in the
documentation and/or other materials provided with the distribution.

- Neither the name of Internet Society, IETF or IETF Trust, nor the
names of specific contributors, may be used to endorse or promote
products derived from this software without specific prior written
permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
``AS IS'' AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER
OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL,
EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO,
PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR
PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF
LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

Opus is subject to the royalty-free patent licenses which are
specified at:

Xiph.Org Foundation:
https://datatracker.ietf.org/ipr/1524/

Microsoft Corporation:
https://datatracker.ietf.org/ipr/1914/

Broadcom Corporation:
https://datatracker.ietf.org/ipr/1526/
```

## meshoptimizer vertex cache optimization

`LibFopSLop.Viewer/World/WorldVertexCacheOptimizer.cs` reorders mesh face triangles for the GPU vertex cache. It is
a C# implementation of the greedy score-table method of meshoptimizer's `meshopt_optimizeVertexCache`
(https://github.com/zeux/meshoptimizer), which the official viewer calls from `LLVolumeFace::cacheOptimize`; the
vertex score tables are meshoptimizer's. No meshoptimizer source file is included.

- **Copyright:** Copyright (c) 2016-2025 Arseny Kapoulkine.
- **License:** MIT.

```text
MIT License

Copyright (c) 2016-2025 Arseny Kapoulkine

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Emoji shortcodes

`LibFopSLop.Viewer/Services/Assets/emoji.tsv` is a reformatted subset of the official viewer's emoji data
(`newview/skins/default/xui/en/emoji_characters.xml`, `emoji_categories.xml` and `app_settings/emoji_groups.xml`):
characters, shortcodes, categories and picker groups, single code points only. The characters and shortcodes come from
the viewer's `emoji_shortcodes` package (https://github.com/secondlife/3p-emoji-shortcodes), built from Emojibase data.

- **Copyright:** Copyright 2017-2019 Miles Johnson.
- **License:** MIT (the package's `LICENSES/emojibase-license.txt`).

The groups and category names are viewer data under the LGPL-2.1 terms above.

## Built-in animation names

`LibFopSLop.Client/Animations/BuiltInAnimations.cs` is generated from the ids and names in the official viewer's
`llcharacter/llanimationstates.cpp`. It is viewer data under the LGPL-2.1 terms above.

## Key binding defaults and control labels

`LibFopSLop.Client/Links/SlKeyBindings.Data.cs` is generated from the official viewer's default key bindings
(`newview/app_settings/key_bindings.xml`) and the control labels and tooltips of
`newview/skins/default/xui/en/control_table_contents_*.xml`. Keybinding links in chat show these labels and keys. It
is viewer data under the LGPL-2.1 terms above.

## LSL and SLua keyword definitions

`LibFopSLop.Viewer/Scripting/Assets/lsl_keywords.xml` and `lua_keywords.xml` are the generated keyword files of
`secondlife/lsl-definitions` (https://github.com/secondlife/lsl-definitions, `generated/lsl_keywords_pretty.xml` and
`generated/lua_keywords_pretty.xml` at commit 680dd394), with comments and indentation removed. The script editor uses
them when the region sends no keyword files.

```
MIT License

Copyright (c) 2025 Linden Research, Inc.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Trademarks

Second Life is a trademark of Linden Research, Inc. Other product and company names mentioned in
this repository may be trademarks of their respective owners. Use of these names is for
identification and reference only and does not imply endorsement.

## Other dependencies

The projects reference the .NET runtime and the Avalonia UI framework, and the phone app the AndroidX
libraries that come with `Avalonia.Android`. They are distributed under their own licenses. Refer to those projects for their license terms.
