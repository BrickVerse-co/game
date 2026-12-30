set -euo pipefail

# Include the wire format, replicated types, and world serialization.
revision=$(git ls-tree -r HEAD -- BrickVerse/scripts/{network,datamodel,formats,schemas,enums,attributes,shared} BrickVerse.SourceGen | sha256sum | cut -d' ' -f1)
sed -i "s/^build\/network_revision=\"\"$/build\/network_revision=\"$revision\"/" BrickVerse/project.godot
grep -Fx "build/network_revision=\"$revision\"" BrickVerse/project.godot
echo "NETWORK_REVISION=$revision" >> "$GITHUB_ENV"
