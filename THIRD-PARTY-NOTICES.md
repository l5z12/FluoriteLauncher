# Third-party notices

Fluorite Launcher is licensed under the GNU General Public License, version 3 (see `LICENSE`). It includes the
following third-party material.

## Prism Launcher instance icons

`src/Fluorite.App/Assets/InstanceIcons/` holds Prism Launcher's built-in instance icons, so that Prism and MultiMC
instances that use them (`iconKey` in `instance.cfg`) show the same icon in Fluorite. They are unmodified copies of
`launcher/resources/multimc/*/instances/` from https://github.com/PrismLauncher/PrismLauncher (commit `7cbd473`). For
each icon, the scalable version is used where there is one, otherwise the largest PNG.

    Prism Launcher - Minecraft Launcher
    Copyright (C) 2022-2026 Prism Launcher Contributors

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU General Public License as published by
    the Free Software Foundation, version 3.

The `*_legacy` icons, and others that predate Prism, come from MultiMC:

    Copyright 2013-2021 MultiMC Contributors

    Licensed under the Apache License, Version 2.0 (the "License");
    you may not use this file except in compliance with the License.
    You may obtain a copy of the License at

        http://www.apache.org/licenses/LICENSE-2.0

    Unless required by applicable law or agreed to in writing, software
    distributed under the License is distributed on an "AS IS" BASIS,
    WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
    See the License for the specific language governing permissions and
    limitations under the License.

The icons named `fabricmc`, `quiltmc`, `neoforged`, `forge`, `liteloader`, `modrinth`, `ftb_logo`, `ftb_glow` and
`prismlauncher` show the logos of those projects, which remain their owners' trademarks. Fluorite shows them only for
instances that already use them.

## Fluent UI System Icons

The website (`website/`) shows icons from Microsoft's Fluent UI System Icons
(https://github.com/microsoft/fluentui-system-icons), built into its pages by the `fluentui-astro-icons` package.
The `.flconfig` file icon (`tools/assets/ic_fluent_settings_48_color.svg`, rendered by `tools/generate-assets.py`)
also incorporates `ic_fluent_settings_48_color.svg`, and the `.mrpack` modpack file icon
(`tools/assets/ic_fluent_archive_48_filled.svg`, recolored and rendered by `tools/generate-assets.py`) incorporates
`ic_fluent_archive_48_filled.svg`, both from Fluent UI System Icons.

    MIT License

    Copyright (c) 2020 Microsoft Corporation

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
