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

## SMAA anti-aliasing

The SMAA (Subpixel Morphological Anti-Aliasing) shaders and lookup tables in
`LibFopSLop.Avalonia/Shaders` are ported from the secondlife/viewer SMAA integration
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
(https://github.com/uclouvain/openjpeg, pinned commit recorded in `LibFopSLop.Jpeg2000/UPSTREAM.md`),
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

## Trademarks

Second Life is a trademark of Linden Research, Inc. Other product and company names mentioned in
this repository may be trademarks of their respective owners. Use of these names is for
identification and reference only and does not imply endorsement.

## Other dependencies

The projects reference the .NET runtime and the Avalonia UI framework, which are distributed under
their own licenses. Refer to those projects for their license terms.
