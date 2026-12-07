# Viewer character assets

The files under `Assets/` are the Second Life avatar character data from the official
viewer source tree (`newview/character`):

- `avatar_skeleton.xml` - joint hierarchy, pivots, collision volumes and attachment points
- `avatar_lad.xml` - visual parameters, skeletal distortions, morph targets, layers and drivers
- `avatar_*.llm` - Linden Binary Mesh base bodies and LODs
- `Assets/Layers/*.tga` - the monochrome alpha masks referenced by `avatar_lad.xml` layer parameters

They were copied without modification. The viewer source distributes these files with the
GNU Lesser General Public License, version 2.1. A copy of that license is included at
`Assets/COPYING-LGPL-2.1.txt`.

Copyright (C) 2001-2025 Linden Research, Inc. All rights reserved except as licensed.

These assets are data from the viewer distribution, not code from this project. Code in
this directory that reads them is a clean-room C# implementation of the documented file
formats.
