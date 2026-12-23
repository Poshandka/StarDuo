"""Choose a fresh file name for a complete IPA or desktop ZIP."""
import os


def available_name(directory, version, target):
    suffix = {'ipa': '.ipa', 'mac': '-Mac.zip'}[target]
    first = directory / ('Stardew-' + version + suffix)
    result = first
    number = 2
    while os.path.lexists(result):
        result = first.with_stem(f'{first.stem} ({number})')
        number += 1
    return result
