import React from 'react';
import { designTokens, INDENT, STACK_ALIGN, STACK_DIRECTION, STACK_GAP, StackView, Text, TEXT_SIZE, TEXT_VIEW, TEXT_WHITE_SPACE, View, VIEW_BG_VIEW } from '@veeam/components';
import styled from 'styled-components';

/** A white block on the grey page, as the portal draws its widgets: one per group of settings. */
export const Panel: React.FC<{ children: React.ReactNode }> = ({ children }) => (
    <View backgroundView={VIEW_BG_VIEW.neutral} spaceAll={INDENT.m} style={{ borderRadius: designTokens.widgetBorderRadius.getVar() }}>
        {/* Column stated: StackView lays its children in a row by default. */}
        <StackView direction={STACK_DIRECTION.column} align={STACK_ALIGN.start} gap={STACK_GAP.m} style={{ width: '100%' }}>
            {children}
        </StackView>
    </View>
);

// A long help text wraps at a readable width instead of running across the whole page.
const Help = styled.div`
    max-width: 760px;
    white-space: normal;
`;

/** The explanation under a control, smaller and grey. */
export const HelpText: React.FC<{ children: React.ReactNode }> = ({ children }) => (
    <Help>
        <Text view={TEXT_VIEW.secondary} size={TEXT_SIZE.s} whitespace={TEXT_WHITE_SPACE.normal}>{children}</Text>
    </Help>
);
